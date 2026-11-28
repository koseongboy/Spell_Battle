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
        public int Stacks; // 중첩 수 (Modifier 계열은 배수/비율)
        public int Duration; // 남은 턴 수. -1은 영구 지속, *_Hit 계열은 남은 횟수

        // NGO 네트워크 직렬화 규칙
        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter {
            serializer.SerializeValue(ref Type);
            serializer.SerializeValue(ref Stacks);
            serializer.SerializeValue(ref Duration);
        }

        public bool Equals(StatusData other) {
            return Type == other.Type && Stacks == other.Stacks && Duration == other.Duration;
        }


    }

    /// <summary>
    /// 플레이어 1명의 전투 상태(체력·마나·보호막·상태이상)와 카드 모듈(덱·손패·무덤)을 보유한다.
    /// 모든 수치는 NetworkVariable/NetworkList로 동기화되며, 변경 함수는 서버에서만 동작한다.
    /// </summary>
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
        public NetworkVariable<int> FinalMana = new NetworkVariable<int>(20); // 최대 마나 성장 상한
        public NetworkVariable<int> CurrentMana = new NetworkVariable<int>(4);
        public NetworkVariable<int> Shield = new NetworkVariable<int>(0);
        public NetworkVariable<Property> LastProperty = new NetworkVariable<Property>(Property.None); // 직전 주문의 메인 속성


        // 적용 중인 상태이상 목록 (컬렉션 동기화를 위해 NetworkList 사용)
        public NetworkList<StatusData> ActiveStatuses;

        [Header("Card Modules")] public DeckModel Deck;
        public GraveyardModel Graveyard;
        public HandModel Hand;

        // 카드 선택 중 사용 예정 마나 (로컬 UI 미리보기 전용, 동기화하지 않음)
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
            // NetworkList는 NetworkBehaviour 초기화 전에 생성되어야 하므로 Awake에서 할당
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
        // [서버 전용] 스탯 조작 (주로 EffectCommand에서 호출)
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

        // 마나가 충분할 때만 차감하고 성공 여부를 반환 (주문 제출 시 서버 측 검증에 사용)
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


        // 횟수제 상태이상(*_Hit)의 남은 횟수(Duration)를 차감하고, 0 이하가 되면 제거
        public void ConsumeStatusCharge(StatusType type, int chargesToConsume = 1) {
            if (!IsServer) return;

            for (int i = ActiveStatuses.Count - 1; i >= 0; i--) {
                if (ActiveStatuses[i].Type == type) {
                    var status = ActiveStatuses[i];
                    status.Duration -= chargesToConsume;

                    if (status.Duration <= 0) {
                        ActiveStatuses.RemoveAt(i);
                        Debug.Log($"[Player {OwnerClientId}] {type} 방어 횟수가 소모되어 파괴되었습니다.");
                    }
                    else {
                        ActiveStatuses[i] = status; // struct 복사본이므로 다시 대입해야 동기화됨
                        Debug.Log($"[Player {OwnerClientId}] {type} 방어 횟수 차감! 남은 횟수: {status.Duration}");
                    }
                }
            }
        }

        public void ManaHeal(int amount) {
            if (!IsServer) return;
            CurrentMana.Value = Mathf.Min(MaxMana.Value, CurrentMana.Value + amount);
        }

        // 최대 마나 성장 (FinalMana를 넘지 않음)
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
        // [서버 전용] 상태이상(스택) 관리
        // ==========================================

        /// <summary>
        /// 상태이상 부여. 속성별로 중첩 규칙이 다르다.
        /// - 발화: 부여할 때마다 별도 인스턴스로 추가 (각자 지속시간이 따로 흐름)
        /// - 빙결: 스택 합산 + 지속시간 갱신
        /// - 응축/예언: 스택 합산 + 영구 지속(-1)
        /// - 그 외: 스택 합산 + 더 긴 지속시간 유지
        /// </summary>
        public void AddStatus(StatusType type, int stacks, int duration = 1) {
            if (!IsServer) return;
            if (type == StatusType.None || stacks == 0) {
                Debug.LogWarning($"[Player {OwnerClientId}] 유효하지 않은 상태이상 부여를 무시합니다. ({type}, {stacks}스택)");
                return;
            }

            if (type == StatusType.Ignite) {
                // 지속시간 0 이하의 발화는 영원히 만료되지 않으므로 최소 1턴으로 보정
                if (duration <= 0) duration = 1;
                ActiveStatuses.Add(new StatusData { Type = type, Stacks = stacks, Duration = duration });
                Debug.Log($"[Player {OwnerClientId}] {type} 별도 부여됨! ({duration}턴)");
                return;
            }

            // 이미 같은 상태이상이 있으면 하나로 합산
            for (int i = 0; i < ActiveStatuses.Count; i++) {
                if (ActiveStatuses[i].Type == type) {
                    var status = ActiveStatuses[i];
                    status.Stacks += stacks;

                    if (type == StatusType.Freeze) {
                        status.Duration = duration;
                    }
                    else if (type == StatusType.ArcaneStack || type == StatusType.Prophecy) {
                        status.Duration = -1;
                    }
                    else {
                        status.Duration = Mathf.Max(status.Duration, duration);
                    }

                    ActiveStatuses[i] = status;
                    Debug.Log($"[Player {OwnerClientId}] {type} 중첩 및 갱신! 총 {status.Stacks}스택");
                    return;
                }
            }

            // 처음 부여되는 경우 새로 추가
            if (type == StatusType.ArcaneStack || type == StatusType.Prophecy) duration = -1;
            ActiveStatuses.Add(new StatusData { Type = type, Stacks = stacks, Duration = duration });
            Debug.Log($"[Player {OwnerClientId}] {type} {stacks}스택 새로 부여됨!");
        }

        public int GetStatusStack(StatusType type) {
            int totalStacks = 0;
            // 발화처럼 여러 인스턴스로 나뉜 경우도 있으므로 전체 합산
            foreach (var status in ActiveStatuses) {
                if (status.Type == type) totalStacks += status.Stacks;
            }

            return totalStacks;
        }
        
        // 같은 타입의 모든 상태이상 지속시간 연장 (영구 지속(-1)은 제외)
        public void ExtendStatusDuration(StatusType type, int amountToExtend) {
            if (!IsServer) return;

            for (int i = 0; i < ActiveStatuses.Count; i++) {
                if (ActiveStatuses[i].Type == type) {
                    var status = ActiveStatuses[i];

                    if (status.Duration > 0) {
                        status.Duration += amountToExtend;
                        ActiveStatuses[i] = status;
                        Debug.Log($"[Player {OwnerClientId}] {type}의 지속 턴 수가 {amountToExtend}만큼 증가했습니다.");
                    }
                }
            }
        }
        
        // 스택을 소모하지 않고 효과만 1회 발동 (발화 피해 1회, 빙결 폭발 등)
        public void TriggerStatusEffect(StatusType type) {
            if (!IsServer) return;

            int totalStacks = GetStatusStack(type);
            if (totalStacks <= 0) return;

            switch (type) {
                case StatusType.Ignite:
                    TakeDamage(totalStacks, DamageType.Ignite);
                    Debug.Log($"{type} 강제 1회 발동! 데미지: {totalStacks}");
                    break;
                case StatusType.Freeze:
                    // 빙결 폭발: 스택 × 2 피해
                    int freezeDamage = totalStacks * 2; 
                    TakeDamage(freezeDamage, DamageType.Direct);
                    Debug.Log($"❄️ {type} 강제 폭발! 데미지: {freezeDamage}");
                    break;
            }
        }
        
        // 현재 적용 중인 해당 상태이상의 스택을 배수로 증폭
        public void MultiplyStatusStack(StatusType type, int multiplier) {
            if (!IsServer) return;

            for (int i = 0; i < ActiveStatuses.Count; i++) {
                if (ActiveStatuses[i].Type == type) {
                    var status = ActiveStatuses[i];
                    status.Stacks *= multiplier;
                    ActiveStatuses[i] = status;
                    Debug.Log($"[Player {OwnerClientId}] {type}의 스택이 {multiplier}배로 증가했습니다! (현재: {status.Stacks})");
                }
            }
        }

        // ==========================================
        // [서버 전용] 카드 이동 (CardMovementCommand에서 호출)
        // ==========================================
        /// <param name="sourceCardId">효과를 발동한 카드 ID (ShuffleSelfToDeck)</param>
        /// <param name="propertyFilter">대상 카드 속성 필터 (ShuffleGraveToDeck, None이면 제한 없음)</param>
        public void ProcessCardMovement(EffectType moveType, int count, string specificCardId = "",
            int sourceCardId = -1, Property propertyFilter = Property.None) {
            if (!IsServer) return;

            switch (moveType) {
                case EffectType.DrawCard:
                    // 카드 내용은 HandModel이 주인에게만 전송
                    for (int i = 0; i < count; i++) {
                        Deck.DrawCard();
                    }

                    // 상대에게는 장수만 알려 카드 정보 노출 없이 뒷면 연출만 재생
                    ulong enemyId = GetEnemyClientId();
                    PlayEnemyDrawAnimationClientRpc(count, RpcTarget.Single(enemyId, RpcTargetUse.Temp));
                    break;

                case EffectType.ShuffleSpecificCardToDeck:
                    // 카드 데이터의 ID는 문자열로 들어오므로 int로 변환
                    if (int.TryParse(specificCardId, out int parsedCardId)) {
                        // 매번 섞지 않고 모두 넣은 뒤 한 번만 셔플
                        for (int i = 0; i < count; i++) {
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
        // [서버 전용] 페이즈 진입 시 상태 처리 (PhaseManager가 페이즈 변경마다 호출)
        // ==========================================
        public void HandlePhaseEffects(GamePhase phase, bool isMyTurn) {
            if (!IsServer) return;

            // 내 턴 종료(End): 발화 피해 → 상태이상 지속시간 감소
            if (phase == GamePhase.End && isMyTurn) {
                if (!IsServer) return;

                int totalIgniteStacks = GetStatusStack(StatusType.Ignite);
                if (totalIgniteStacks > 0) {
                    BroadcastPhaseVFX(EffectCommands.VFXType.AddStatus, StatusType.Ignite);
                    // Ignite 타입으로 전달해야 발화 증폭(IgniteDamageMultiplier)이 적용됨
                    TakeDamage(totalIgniteStacks, DamageType.Ignite);
                    Debug.Log($"발화 효과 발동! 기본 데미지: {totalIgniteStacks}");
                }

                // 지속시간 1턴 감소, 만료 시 제거 (삭제가 있으므로 역순 순회)
                for (int i = ActiveStatuses.Count - 1; i >= 0; i--) {
                    var status = ActiveStatuses[i];

                    // 횟수제는 피격 시에만 차감
                    if (status.Type == StatusType.DamageReduction_Hit) continue;

                    // 영구 지속(-1)은 감소 대상 아님
                    if (status.Duration > 0) {
                        status.Duration--;
                        if (status.Duration == 0) {
                            BroadcastPhaseVFX(EffectCommands.VFXType.DetonateStatus, status.Type);
                            ActiveStatuses.RemoveAt(i);
                        }
                        else {
                            ActiveStatuses[i] = status;
                        }
                    }
                }
            }

            // 내 턴 시작(Draw): 마나 전량 회복
            if (phase == GamePhase.Draw && isMyTurn) {
                CurrentMana.Value = MaxMana.Value;
                Debug.Log($"[Player {OwnerClientId}] 턴 시작, 마나가 가득 찼습니다.");
            }
        }


        // ==========================================
        // [서버 → 클라이언트] 연출용 RPC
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

        // 커맨드 외부(턴 종료 처리 등)에서 발생한 VFX 요청. 구독자(SpellController)가 호스트·게스트 양쪽에 재생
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