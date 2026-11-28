using Unity.Netcode;
using UnityEngine;
using System;
using System.Collections.Generic;
using Models.TurnModel;
using Cards.CardUIDatas;
using Cards.EffectInfos;
using Models.CardModels;
using SpellBattle.Core.Rules;

namespace Models.PlayerModels {
    public struct StatusData : INetworkSerializable, IEquatable<StatusData> {
        public StatusType Type;
        public int Stacks; // 중첩 수
        public int Duration; // 지속 턴 수
        
        // NGO가 이 데이터를 0과 1로 변환(직렬화)하는 규칙
        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter {
            serializer.SerializeValue(ref Type);
            serializer.SerializeValue(ref Stacks);
            serializer.SerializeValue(ref Duration);
        }

        public bool Equals(StatusData other) {
            return Type == other.Type && Stacks == other.Stacks && Duration == other.Duration;
        }


    }

    public class PlayerModel : NetworkBehaviour
    {
        public static event Action<PlayerModel> OnPlayerSpawned;

        [Header("Default Settings (Inspector)")]
        [SerializeField] private int defaultMaxHealth = 30;
        [SerializeField] private int defaultMaxMana = 4;

        [Header("Stats")]
        public NetworkVariable<int> MaxHealth = new NetworkVariable<int>(30);
        public NetworkVariable<int> CurrentHealth = new NetworkVariable<int>(30);

        public NetworkVariable<int> MaxMana = new NetworkVariable<int>(4);
        public NetworkVariable<int> FinalMana = new NetworkVariable<int>(20);
        public NetworkVariable<int> CurrentMana = new NetworkVariable<int>(4);
        public NetworkVariable<int> Shield = new NetworkVariable<int>(0);
        public NetworkVariable<Property> LastProperty = new NetworkVariable<Property>(Property.None);


        // 네트워크로 자동 동기화되는 상태이상 리스트
        // (일반 List나 Dictionary는 동기화가 안 되기 때문에 반드시 NetworkList를 써야 합니다!)
        public NetworkList<StatusData> ActiveStatuses;

        [Header("Card Modules")] public DeckModel Deck;
        public GraveyardModel Graveyard;
        public HandModel Hand; 
        private int _expectedManaCost = 0;
        public int ExpectedManaCost
        {
            get { return _expectedManaCost; }
            set 
            {
                if (_expectedManaCost != value) 
                {
                    _expectedManaCost = value;
                    OnExpectedManaChanged?.Invoke(_expectedManaCost);
                }
            }
        }
        public event Action<int> OnExpectedManaChanged;

        private void Awake() {
            // NetworkList는 반드시 Awake에서 공간을 할당해 주어야 합니다.
            ActiveStatuses = new NetworkList<StatusData>();
        }
        public static event Action<PlayerModel> OnPlayerDespawned;

        // 턴 종료 시 발화 피해 등 페이즈 효과 연출 요청 (연출 담당이 구독하여 RPC/VFX 처리)
        public static event Action<PlayerModel, EffectCommands.VFXType, StatusType> OnPhaseVisualEffect;

        // 현재 스폰되어 있는 플레이어 목록 (씬 전체 검색 대신 사용)
        private static readonly List<PlayerModel> spawnedPlayers = new List<PlayerModel>();
        public static IReadOnlyList<PlayerModel> SpawnedPlayers => spawnedPlayers;

        public override void OnNetworkSpawn() {
            if (IsServer) {
                MaxHealth.Value = defaultMaxHealth;
                CurrentHealth.Value = defaultMaxHealth;
                
                MaxMana.Value = defaultMaxMana;
                CurrentMana.Value = defaultMaxMana;
            }
            if (!spawnedPlayers.Contains(this)) spawnedPlayers.Add(this);
            OnPlayerSpawned?.Invoke(this); 
            
            Debug.Log($"[PlayerModel] {gameObject.name} 스폰 완료, 이벤트 방송 송출!");
        }

        public override void OnNetworkDespawn() {
            spawnedPlayers.Remove(this);
            OnPlayerDespawned?.Invoke(this);
            base.OnNetworkDespawn();
        }

        // ==========================================
        // [서버 전용 권한] 스탯 조작 함수들 (카드가 발동될 때 호출됨)
        // ==========================================

        public void TakeDamage(int amount, DamageType dmgType = DamageType.Direct, PlayerModel source = null) {
            if (!IsServer) return;

            // 자해(태동, 이치 등)에는 공격자 보정/반사/흡혈을 적용하지 않습니다.
            bool hasAttacker = source != null && source != this;

            var modifiers = new DefenderModifiers {
                TurnReductionPct = GetStatusStack(StatusType.DamageReduction_Turn),
                HitReductionPct = GetStatusStack(StatusType.DamageReduction_Hit),
                IgniteMultiplier = GetStatusStack(StatusType.IgniteDamageMultiplier),
                ReductionPct = GetStatusStack(StatusType.DamageReduction),
                ReflectPct = hasAttacker ? GetStatusStack(StatusType.DamageReflect) : 0,
            };
            var attacker = hasAttacker
                ? new AttackerModifiers {
                    DamageBonusPct = source.GetStatusStack(StatusType.DamageMultiplier),
                    LifestealPct = source.GetStatusStack(StatusType.Lifesteal),
                }
                : default;
            DamageResult result = DamageCalculator.Calculate(amount, dmgType, modifiers, Shield.Value, attacker);

            // 횟수 기반 데미지 감소는 데미지를 줄인 직후 횟수(Duration) 1 차감
            if (result.ConsumedHitReduction) ConsumeStatusCharge(StatusType.DamageReduction_Hit, 1);

            Shield.Value = result.ShieldAfter;
            CurrentHealth.Value = Mathf.Max(0, CurrentHealth.Value - result.HealthLoss);

            if (hasAttacker) {
                // 반사 피해는 Reflect 타입이므로 다시 반사되지 않습니다.
                if (result.ReflectDamage > 0) source.TakeDamage(result.ReflectDamage, DamageType.Reflect, this);
                if (result.LifestealHeal > 0) source.Heal(result.LifestealHeal);
            }
        }

        public void Heal(int amount) {
            if (!IsServer) return;
            CurrentHealth.Value = Mathf.Min(MaxHealth.Value, CurrentHealth.Value + amount);
        }

        public bool TryUseMana(int amount) {
            if (!IsServer) return false;
            if (CurrentMana.Value - amount >= 0) {
                CurrentMana.Value -= amount;
                return true;
            }
            else {
                return false;
            }
        }

        // 해당 상태이상 스택을 모두 제거하고, 제거된 총 스택 수를 반환합니다.
        public int ConsumeAllStatus(StatusType type) {
            if (!IsServer) return 0;

            int consumedStacks = 0;
            // NetworkList 삭제 시에는 반드시 역순으로 순회해야 인덱스 오류가 발생하지 않습니다.
            for (int i = ActiveStatuses.Count - 1; i >= 0; i--) {
                if (ActiveStatuses[i].Type == type) {
                    consumedStacks += ActiveStatuses[i].Stacks;
                    ActiveStatuses.RemoveAt(i);
                }
            }

            Debug.Log($"[Player {OwnerClientId}] {type} 스택 {consumedStacks}개가 모두 소모/기폭되었습니다.");
            return consumedStacks;
        }


        // 특정 상태이상의 'Duration(여기서는 횟수로 취급)'을 원하는 만큼만 깎는 함수
        public void ConsumeStatusCharge(StatusType type, int chargesToConsume = 1) {
            if (!IsServer) return;

            // NetworkList 삭제/수정은 반드시 역순으로 진행
            for (int i = ActiveStatuses.Count - 1; i >= 0; i--) {
                if (ActiveStatuses[i].Type == type) {
                    var status = ActiveStatuses[i];
                    status.Duration -= chargesToConsume; // Duration을 횟수로 취급하여 차감

                    if (status.Duration <= 0) {
                        ActiveStatuses.RemoveAt(i);
                        Debug.Log($"[Player {OwnerClientId}] {type} 방어 횟수가 소모되어 파괴되었습니다.");
                    }
                    else {
                        ActiveStatuses[i] = status; // 차감된 횟수로 NetworkList 갱신
                        Debug.Log($"[Player {OwnerClientId}] {type} 방어 횟수 차감! 남은 횟수: {status.Duration}");
                    }
                }
            }
        }

        public void ManaHeal(int amount) {
            if (!IsServer) return;
            CurrentMana.Value = Mathf.Min(MaxMana.Value, CurrentMana.Value + amount);
        }

        public void IncreaseMaxMana(int amount) {
            if (!IsServer) return;
            MaxMana.Value = Mathf.Min(MaxMana.Value + amount, FinalMana.Value);
        }

        public void AddShield(int amount) {
            if (!IsServer) return;

            int shieldBoostPct = GetStatusStack(StatusType.ShieldGainBoost);
            Shield.Value = Mathf.Max(0, Shield.Value + DamageCalculator.ApplyShieldBoost(amount, shieldBoostPct));
        }

        // 보호막을 모두 소모하고 소모량을 반환 (황폐)
        public int ConsumeAllShield() {
            if (!IsServer) return 0;
            int consumed = Shield.Value;
            Shield.Value = 0;
            return consumed;
        }

        // 마나를 모두 소모하고 소모량을 반환 (광신도)
        public int ConsumeAllMana() {
            if (!IsServer) return 0;
            int consumed = CurrentMana.Value;
            CurrentMana.Value = 0;
            return consumed;
        }

        // ==========================================
        // [서버 전용] 이번 게임 동안 사용한 속성별 주문 수 (용오름 등)
        // ==========================================
        private readonly Dictionary<Property, int> spellsCastByProperty = new Dictionary<Property, int>();

        public void RecordSpellCast(Property mainProperty) {
            if (!IsServer || mainProperty == Property.None) return;
            spellsCastByProperty.TryGetValue(mainProperty, out int count);
            spellsCastByProperty[mainProperty] = count + 1;
        }

        public int GetSpellsCastCount(Property property) {
            return spellsCastByProperty.TryGetValue(property, out int count) ? count : 0;
        }

        // ==========================================
        // [서버 전용 권한] 상태이상(스택) 관리 시스템
        // ==========================================

        public void AddStatus(StatusType type, int stacks, int duration = 1) {
            if (!IsServer) return;
            if (type == StatusType.None || stacks == 0) {
                Debug.LogWarning($"[Player {OwnerClientId}] 유효하지 않은 상태이상 부여를 무시합니다. ({type}, {stacks}스택)");
                return;
            }

            // 1. 불(발화) : 무조건 별개의 인스턴스로 분리해서 추가
            if (type == StatusType.Ignite) {
                // 지속시간 0 이하의 발화는 영원히 만료되지 않으므로 최소 1턴으로 보정
                if (duration <= 0) duration = 1;
                ActiveStatuses.Add(new StatusData { Type = type, Stacks = stacks, Duration = duration });
                Debug.Log($"[Player {OwnerClientId}] {type} 별도 부여됨! ({duration}턴)");
                return;
            }

            // 2. 얼음(빙결), 비전(응축), 공허(예언) : 하나로 합치는 로직
            for (int i = 0; i < ActiveStatuses.Count; i++) {
                if (ActiveStatuses[i].Type == type) {
                    var status = ActiveStatuses[i];
                    status.Stacks += stacks;

                    // 속성에 따른 갱신 규칙 적용
                    if (type == StatusType.Freeze) {
                        // 빙결: 기획서대로 들어온 duration으로 덮어씌움 (갱신)
                        status.Duration = duration;
                    }
                    else if (type == StatusType.ArcaneStack || type == StatusType.Prophecy) {
                        // 비전/공허: 영원히 사라지지 않음 (-1을 무한대의 의미로 사용)
                        status.Duration = -1;
                    }
                    // 그 외 상태이상(Shield 등)은 가장 긴 턴 수를 유지하거나 기획에 맞게 처리
                    else {
                        status.Duration = Mathf.Max(status.Duration, duration);
                    }

                    ActiveStatuses[i] = status;
                    Debug.Log($"[Player {OwnerClientId}] {type} 중첩 및 갱신! 총 {status.Stacks}스택");
                    return;
                }
            }

            // 기존에 없었다면 새로 추가 (비전/공허는 애초에 무한대(-1)로 세팅)
            if (type == StatusType.ArcaneStack || type == StatusType.Prophecy) duration = -1;
            ActiveStatuses.Add(new StatusData { Type = type, Stacks = stacks, Duration = duration });
            Debug.Log($"[Player {OwnerClientId}] {type} {stacks}스택 새로 부여됨!");
        }

        public int GetStatusStack(StatusType type) {
            int totalStacks = 0;
            // 발화처럼 여러 개로 나뉘어 있을 수 있으므로 모두 합산해서 반환합니다.
            foreach (var status in ActiveStatuses) {
                if (status.Type == type) totalStacks += status.Stacks;
            }

            return totalStacks;
        }
        
        // 상태이상의 연장 (예: 발화 지속시간 증가)
        public void ExtendStatusDuration(StatusType type, int amountToExtend) {
            if (!IsServer) return;

            // NetworkList를 순회하면서 같은 타입의 상태이상을 모두 찾음
            for (int i = 0; i < ActiveStatuses.Count; i++) {
                if (ActiveStatuses[i].Type == type) {
                    var status = ActiveStatuses[i];
                    
                    // 영구 지속(-1)이 아닐 때만 연장
                    if (status.Duration > 0) {
                        status.Duration += amountToExtend;
                        ActiveStatuses[i] = status; // 변경된 값 덮어쓰기
                        Debug.Log($"[Player {OwnerClientId}] {type}의 지속 턴 수가 {amountToExtend}만큼 증가했습니다.");
                    }
                }
            }
        }
        
        // 상태이상 소모 없이 1회 강제 발동 (예: 빙결 폭발, 발화 강제 1회 틱)
        public void TriggerStatusEffect(StatusType type) {
            if (!IsServer) return;

            int totalStacks = GetStatusStack(type);
            if (totalStacks <= 0) return;

            switch (type) {
                case StatusType.Ignite:
                    // 도트 데미지 강제 1회 적용
                    TakeDamage(totalStacks, DamageType.Ignite);
                    Debug.Log($"{type} 강제 1회 발동! 데미지: {totalStacks}");
                    break;
                case StatusType.Freeze:
                    // 빙결 폭발 (추가 데미지) 구현 - 기획에 맞게 데미지 공식 세팅 (예: 스택 * 2)
                    int freezeDamage = totalStacks * 2; 
                    TakeDamage(freezeDamage, DamageType.Direct);
                    Debug.Log($"❄️ {type} 강제 폭발! 데미지: {freezeDamage}");
                    break;
            }
        }
        
        // 상태이상 중첩 수 배수 증가 (예: 다음 발화 스택 적용량 2배)
        public void MultiplyStatusStack(StatusType type, int multiplier) {
            if (!IsServer) return;

            for (int i = 0; i < ActiveStatuses.Count; i++) {
                if (ActiveStatuses[i].Type == type) {
                    var status = ActiveStatuses[i];
                    status.Stacks *= multiplier;
                    ActiveStatuses[i] = status; // 변경된 값 덮어쓰기
                    Debug.Log($"[Player {OwnerClientId}] {type}의 스택이 {multiplier}배로 증가했습니다! (현재: {status.Stacks})");
                }
            }
        }

        // ==========================================
        // [서버 전용 권한] 카드 이동 메인 로직
        // ==========================================
        /// <param name="sourceCardId">효과를 발동한 카드 ID (ShuffleSelfToDeck)</param>
        /// <param name="propertyFilter">대상 카드 속성 필터 (ShuffleGraveToDeck, None이면 제한 없음)</param>
        public void ProcessCardMovement(EffectType moveType, int count, string specificCardId = "",
            int sourceCardId = -1, Property propertyFilter = Property.None) {
            if (!IsServer) return;

            switch (moveType) {
                case EffectType.DrawCard:
                    // 카드를 count만큼 뽑음 (HandModel 내부에서 주인에게만 자동 RPC 전송됨)
                    for (int i = 0; i < count; i++) {
                        Deck.DrawCard();
                    }

                    // 상대방 클라이언트에게는 "N장 뽑았다"는 사실만 전송하여 뒷면 애니메이션 재생
                    ulong enemyId = GetEnemyClientId();
                    PlayEnemyDrawAnimationClientRpc(count, RpcTarget.Single(enemyId, RpcTargetUse.Temp));
                    break;

                case EffectType.ShuffleSpecificCardToDeck:
                    // string으로 들어온 특정 카드 ID를 int로 파싱 (기획상 ID가 int이므로)
                    if (int.TryParse(specificCardId, out int parsedCardId)) {
                        for (int i = 0; i < count; i++) {
                            // shuffleAfter를 false로 두고 다 넣은 뒤 마지막에 한 번만 셔플
                            Deck.InsertCard(parsedCardId, shuffleAfter: false);
                        }

                        Deck.Shuffle();
                    }
                    else {
                        Debug.LogWarning($"[Player {OwnerClientId}] 섞어 넣을 카드 ID '{specificCardId}'를 해석할 수 없습니다.");
                    }

                    break;

                case EffectType.ShuffleSelfToDeck:
                    if (sourceCardId >= 0) Deck.InsertCard(sourceCardId, shuffleAfter: true);
                    break;

                case EffectType.ShuffleGraveToDeck:
                    var db = Models.CardDatabases.CardDatabase.Instance;
                    for (int i = 0; i < count; i++) {
                        bool taken = Graveyard.TryTakeRandomCard(
                            id => propertyFilter == Property.None || db.GetCardById(id)?.Prop == propertyFilter,
                            out int graveCardId);
                        if (!taken) break;
                        Deck.InsertCard(graveCardId, shuffleAfter: false);
                    }
                    Deck.Shuffle();
                    break;

                case EffectType.DiscardRandom:
                    // HandModel에 무작위로 카드를 버리는 함수 호출
                    for (int i = 0; i < count; i++) {
                        int discardedId = Hand.DiscardRandomCardFromServer();
                        if (discardedId == -1) break;
                        DiscardToGraveyard(discardedId);
                    }

                    break;

                case EffectType.DestroyAllHand:
                    foreach (int cardId in new List<int>(Hand.ServerHand)) {
                        if (Hand.RemoveCardFromServerHand(cardId)) DiscardToGraveyard(cardId);
                    }
                    break;
            }
        }

        private void DiscardToGraveyard(int cardId) {
            Graveyard.AddCardToGraveyard(cardId);
            // 버려진 카드는 모두가 알아야 하므로 전체 클라이언트에게 알림
            NotifyCardDiscardedClientRpc(cardId);
        }

        // ==========================================
        // 턴 자동 동기화 (기획서 반영)
        // ==========================================
        public void HandlePhaseEffects(GamePhase phase, bool isMyTurn) {
            if (!IsServer) return;

            // 내 턴이 끝날 때(End) 처리
            if (phase == GamePhase.End && isMyTurn) {
                if (!IsServer) return;

                // 발화 데미지 적용
                int totalIgniteStacks = GetStatusStack(StatusType.Ignite);
                if (totalIgniteStacks > 0) {
                    BroadcastPhaseVFX(EffectCommands.VFXType.AddStatus, StatusType.Ignite);
                    // 팩트 체크: 여기서 DamageType.Ignite로 명시해서 보냅니다.
                    TakeDamage(totalIgniteStacks, DamageType.Ignite);
                    Debug.Log($"발화 효과 발동! 기본 데미지: {totalIgniteStacks}");
                }

                // 턴 지속시간 감소 및 만료된 상태이상 제거
                for (int i = ActiveStatuses.Count - 1; i >= 0; i--) {
                    var status = ActiveStatuses[i];

                    // 횟수제(Hit) 기반 상태이상은 턴 종료 시점에 턴을 깎지 않고 건너뜀
                    if (status.Type == StatusType.DamageReduction_Hit) continue;

                    // Duration이 -1(영구 지속)인 예언/응축 스택은 깎지 않음
                    if (status.Duration > 0) {
                        status.Duration--; // 1턴 감소
                        if (status.Duration == 0) {
                            BroadcastPhaseVFX(EffectCommands.VFXType.DetonateStatus, status.Type);
                            ActiveStatuses.RemoveAt(i); // 턴이 다 되면 소멸
                        }
                        else {
                            ActiveStatuses[i] = status; // 깎인 턴 수 다시 저장
                        }
                    }
                }
            }

            // 내 턴이 시작할 때(Draw) -> 코스트(마나) 회복
            if (phase == GamePhase.Draw && isMyTurn) {
                CurrentMana.Value = MaxMana.Value;
                Debug.Log($"[Player {OwnerClientId}] 턴 시작, 마나가 가득 찼습니다.");
            }
        }


        // ==========================================
        // [클라이언트 연출용 RPC] 서버가 클라이언트에게 지시
        // ==========================================

        [Rpc(SendTo.SpecifiedInParams)]
        private void PlayEnemyDrawAnimationClientRpc(int count, RpcParams rpcParams = default) {
            Debug.Log($"[Client] 상대방이 카드 {count}장을 뽑았습니다. (뒷면 애니메이션 재생)");
            // TODO: 상대방 덱 -> 상대방 손패 위치로 카드 뒷면 프리팹 날아가는 UI 연출
        }

        [Rpc(SendTo.Everyone)]
        private void NotifyCardDiscardedClientRpc(int discardedCardId) {
            Debug.Log($"[Client] {discardedCardId}번 카드가 버려졌습니다.");
            // TODO: 손패(또는 덱)에서 카드가 무덤으로 날아가는 UI 연출
        }

        private ulong GetEnemyClientId() {
            var turn = Models.TurnModel.TurnModel.Instance;
            return OwnerClientId == turn.HostId.Value ? turn.GuestId.Value : turn.HostId.Value;
        }

        private void BroadcastPhaseVFX(EffectCommands.VFXType vfxType, StatusType statusType = StatusType.None)
        {
            OnPhaseVisualEffect?.Invoke(this, vfxType, statusType);
        }
        
        
        #region DEV

        [ContextMenu("TEST: 데미지 5 받기")]
        public void TestTakeDamage()
        {
            if (!Application.isPlaying) { Debug.LogWarning("플레이 모드에서 실행해주세요."); return; }
            if (!IsServer) { Debug.LogWarning("서버(호스트) 권한이 필요합니다."); return; }
    
            TakeDamage(5); 
            Debug.Log("[Test] 데미지 5 적용 완료. 체력 UI가 깎였는지 확인하세요.");
        }

        [ContextMenu("TEST: 체력 10 회복")]
        public void TestHeal()
        {
            if (!Application.isPlaying || !IsServer) return;
    
            Heal(10);
        }

        [ContextMenu("TEST: 마나 2 사용")]
        public void TestUseMana()
        {
            if (!Application.isPlaying || !IsServer) return;

            if(TryUseMana(2))
                Debug.Log("[Test] 마나 2 사용 완료. 마나 UI 색상이 변했는지 확인하세요.");
            else
                Debug.LogWarning("[Test] 마나가 부족하여 사용할 수 없습니다.");
        }

        [ContextMenu("TEST: 마나 전체 회복")]
        public void TestRestoreMana()
        {
            if (!Application.isPlaying || !IsServer) return;
    
            ManaHeal(MaxMana.Value); // MaxMana만큼 회복
        }

        [ContextMenu("TEST: 발화 2스택 (3턴) 추가")]
        public void TestAddIgnite()
        {
            if (!Application.isPlaying || !IsServer) return;
    
            AddStatus(StatusType.Ignite, 2, 3);
            Debug.Log("[Test] 발화 상태이상 부여 완료. UI에 아이콘이 생성되었는지 확인하세요.");
        }

        [ContextMenu("TEST: 빙결 1스택 (2턴) 추가")]
        public void TestAddFreeze()
        {
            if (!Application.isPlaying || !IsServer) return;
    
            AddStatus(StatusType.Freeze, 1, 2);
        }

        [ContextMenu("TEST: 보호막 5 획득")]
        public void TestAddShield()
        {
            if (!Application.isPlaying || !IsServer) return;
    
            AddShield(5);
        }

        #endregion
    }
}