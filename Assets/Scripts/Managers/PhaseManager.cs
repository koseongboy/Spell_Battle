using System.Collections.Generic;
using Cards.PlayableCards;
using Controllers.PlayerController;
using Controllers.SpellControllers;
using Models.Networks;
using UnityEngine;
using Unity.Netcode;
using Models.TurnModel;
using Models.PlayerModels;
using Controllers.PlayerSetup;
using SpellBattle.Core;
using SpellBattle.Core.Rules;

namespace DefaultNamespace {
    public class PhaseManager : NetworkBehaviour {

        [Header("배틀 씬 진짜 메인 카메라")]
        public GameObject MainCamera;
        [Header("인트로 연출용 카메라")]
        public GameObject IntroCamera;
        [Header("인트로 시간 조절")]
        public float introTime = 5.0f;

        [Header("사운드 세팅")]
        public AudioClip battleBGM;
        public static PhaseManager Instance { get; private set; }

        // PhaseManager.cs 내부 변수 추가
        private HashSet<ulong> phaseReadyPlayers = new HashSet<ulong>();

        private void Awake() {
            if (Instance == null) Instance = this;
            else Destroy(gameObject);
        }
        
        
        private System.Collections.IEnumerator IntroRoutine() {
            // 5초 동안 대기 (이 시간 동안 인트로 카메라 애니메이션이 재생되며 로딩을 숨깁니다)
            yield return new WaitForSeconds(introTime);
            
            Debug.Log("[PhaseManager] 인트로 연출 종료. 게임 시작 (Mulligan 진입)");
            // 5초 뒤에 드디어 페이즈를 넘겨줍니다.
            TurnModel.Instance.CurrentPhase.Value = GamePhase.Mulligan;
        }
        
        public override void OnNetworkSpawn() {
            // 모델의 페이즈 값이 변할 때마다 클라이언트단 로직(UI 띄우기 등)을 실행하도록 구독
            TurnModel.Instance.CurrentPhase.OnValueChanged += HandlePhaseChanged;
            if (NetworkManager.Singleton != null) {
                NetworkManager.Singleton.OnClientDisconnectCallback += HandleClientDisconnect;
            }
        }

        public override void OnNetworkDespawn() {
            if (TurnModel.Instance != null)
                TurnModel.Instance.CurrentPhase.OnValueChanged -= HandlePhaseChanged;
            if (NetworkManager.Singleton != null) {
                NetworkManager.Singleton.OnClientDisconnectCallback -= HandleClientDisconnect;
            }
        }

        // ========================================================
        // 1. [서버] 상태 전환 통제
        // ========================================================

        public void OnGameSetupCompleted() {
            if (!IsServer) return;
            Debug.Log("[PhaseManager] 세팅 완료. 5초간 인트로 연출 시작...");
            SetUpBGMClientRpc();
            StartCoroutine(IntroRoutine());
        }

        [Rpc(SendTo.Everyone)]
        public void SetUpBGMClientRpc(RpcParams rpc = default)
        {
            if (battleBGM != null && Managers.VoiceManagers.SoundManager.Instance != null) {
                Managers.VoiceManagers.SoundManager.Instance.SetBgmAudioClip(battleBGM);
            }
        }

        public void OnMulliganCompleted(ulong firstPlayerId) {
            if (!IsServer) return;
            Debug.Log("[PhaseManager] 멀리건 완료. 1턴 Draw 페이즈 진입.");
            TurnModel.Instance.CurrentTurnPlayerId.Value = firstPlayerId;
            TurnModel.Instance.CurrentPhase.Value = GamePhase.Draw;
        }

        public void RequestIncantationPhase(ulong clientId) {
            RequestStartIncantationServerRpc();
        }
        private void HandleClientDisconnect(ulong disconnectedClientId) {
            // 이미 게임이 정상적인 승패 판정으로 끝났다면 중복 처리 방지
            if (TurnModel.Instance.CurrentPhase.Value == GamePhase.EndGame) return;

            ulong myId = NetworkManager.Singleton.LocalClientId;

            if (IsServer) {
                // 👑 [호스트 입장] 나간 클라이언트가 내가 아니라면? 👉 게스트가 나간 것!
                if (disconnectedClientId != myId) {
                    Debug.Log($"[PhaseManager] 🚨 게스트(ID: {disconnectedClientId}) 탈주 감지! 페이즈 이동 없이 즉시 승리 처리합니다.");
                    ForceLocalWinDueToDisconnect();
                }
            } 
            else {
                // 👥 [게스트 입장] 서버가 터지거나 호스트가 나가면 게스트의 Disconnect 콜백이 호출됩니다.
                // 내가 스스로 '나가기'를 누른 게 아니라면 호스트가 튕긴 것이므로 즉시 승리 처리합니다.
                Debug.Log($"[PhaseManager] 🚨 호스트(서버) 탈주 감지! 페이즈 이동 없이 즉시 승리 처리합니다.");
                ForceLocalWinDueToDisconnect();
            }
        }
        private void ForceLocalWinDueToDisconnect() {
            Debug.Log("[Client] 서버 연결 끊김. 강제 승리 UI를 호출합니다.");
            
            // 기존에 떠 있던 불필요한 UI들을 모조리 가려줍니다.
            HideBattleScreens();

            // 🏆 묻지도 따지지도 않고 내가 이긴 것으로 UI 출력!
            UILoader.Instance.ShowUI(UIKeys.GameEnd_Top, GameEndType.Win);
        }
        

        // ========================================================
        // 2. [클라이언트/서버 공통] 상태 변화 감지 후 액션 집행
        //    서버 규칙 처리(OnServerPhaseEntered)와 화면 연출(PresentPhase)을 분리합니다.
        // ========================================================
        private void HandlePhaseChanged(GamePhase oldPhase, GamePhase newPhase) {
            if (IsServer) OnServerPhaseEntered(newPhase);

            bool isMyTurn = NetworkManager.Singleton.LocalClientId == TurnModel.Instance.CurrentTurnPlayerId.Value;
            PresentPhase(newPhase, isMyTurn);
        }

        // [서버 전용] 페이즈 진입 시 게임 규칙 처리 (페이즈 효과, 드로우, 턴 교대)
        private void OnServerPhaseEntered(GamePhase newPhase) {
            ulong currentTurnPlayerId = TurnModel.Instance.CurrentTurnPlayerId.Value;

            // 페이즈가 바뀔 때마다 모든 플레이어에게 페이즈 효과(발화 피해, 마나 회복 등)를 적용
            foreach (ulong playerId in new[] { TurnModel.Instance.HostId.Value, TurnModel.Instance.GuestId.Value }) {
                PlayerModel player = MatchManager.Instance.GetPlayerById(playerId);
                if (player != null) player.HandlePhaseEffects(newPhase, currentTurnPlayerId == playerId);
            }

            switch (newPhase) {
                case GamePhase.Draw:
                    ExecuteDrawLogic(currentTurnPlayerId);
                    break;
                case GamePhase.End:
                    ExecuteEndPhaseLogic();
                    break;
            }
        }

        // [클라이언트(호스트 포함)] 페이즈 진입 시 화면 연출
        private void PresentPhase(GamePhase newPhase, bool isMyTurn) {
            switch (newPhase) {
                case GamePhase.Mulligan: {
                    if (IntroCamera != null) IntroCamera.SetActive(false);
                    if (MainCamera != null) 
                    {
                        MainCamera.SetActive(true);
                    }


                    NetworkObject localPlayerObj = NetworkManager.Singleton.SpawnManager.GetLocalPlayerObject();

                    if (localPlayerObj != null) {
                        // 내 캐릭터 프리팹에 붙어있는 모델과 핸들러를 연달아 가져온다.
                        PlayerModel myPlayer = localPlayerObj.GetComponent<PlayerModel>();
                        MulliganHandler myHandler = myPlayer.GetComponent<MulliganHandler>();
                        PlayerSetup playerSetupManager = localPlayerObj.GetComponent<PlayerSetup>();
                        StartCoroutine(playerSetupManager.SetupCameraRoutine());

                        UILoader.Instance.ShowUI(UIKeys.Mulligan_FullScreen, myHandler);
                    }
                    else {
                        Debug.LogError("[PhaseManager] 내 로컬 네트워크 오브젝트를 찾을 수 없습니다!");
                    }

                    break;
                }

                case GamePhase.Draw: {
                    UILoader.Instance.HideUI(UIKeys.Mulligan_FullScreen);
                    UILoader.Instance.ShowUI(UIKeys.Ingame_FullScreen);
                    
                    // 턴 UI들 다 해주고
                    UILoader.Instance.HideUI(isMyTurn ? UIKeys.EnemyTurn_Top : UIKeys.MyTurn_Top);
                    UILoader.Instance.ShowUI(isMyTurn ? UIKeys.MyTurn_Top : UIKeys.EnemyTurn_Top);
                    if (UpperTurnUI.Instance != null) {
                        UpperTurnUI.Instance.SetTurnState(isMyTurn);
                    }

                    StartCoroutine(WaitAndInjectUIData());
                    break;
                }

                case GamePhase.Select:
                    UILoader.Instance.ShowUI(UIKeys.Ingame_FullScreen);
                    break;

                case GamePhase.Incantation:
                    if (!isMyTurn) {
                        CommonUIController.Instance.ShowBlackAlert("상대방이 영창 중입니다...");
                        Debug.Log("[Client] 상대 턴! 상대방의 영창을 기다립니다.");
                    }
                    break;

                case GamePhase.Battle:
                    UILoader.Instance.HideUI(UIKeys.Spell_FullScreen);
                    UILoader.Instance.HideUI(UIKeys.SpellResult_FullScreen);
                    break;

                case GamePhase.EndGame:
                    HideBattleScreens();
                    UILoader.Instance.ShowUI(UIKeys.GameEnd_Top, DetermineMyGameResult());
                    break;
            }
        }

        private static void HideBattleScreens() {
            foreach (string key in UIKeys.BattleScreens) {
                UILoader.Instance.HideUI(key);
            }
        }

        private void ExecuteDrawLogic(ulong targetPlayerId) {
            PlayerModel targetPlayer = MatchManager.Instance.GetPlayerById(targetPlayerId);
            if (targetPlayer != null) {
                targetPlayer.Deck.DrawCard();
                Debug.Log($"[Server] 플레이어 {targetPlayerId} 대상 드로우 집행 완료.");
            }
        }


        // [클라이언트 UI 호출용] 턴 종료 버튼을 누르면 실행됨
        public void RequestEndTurn() {
            RequestEndTurnServerRpc();
        }

        // [서버 전용] 마나 증가, 턴 권한 교체, 다음 턴 시작 처리
        private void ExecuteEndPhaseLogic() {
            if (!IsServer) return;

            if (CheckGameEndCondition()) {
                Debug.Log("[PhaseManager] 🚨 발화 데미지로 사망자 발생! EndGame 페이즈로 진입합니다.");
                ServerSetPhase(GamePhase.EndGame);
                return;
            }

            // 1. 턴을 마친 플레이어의 최대 마나 증가
            PlayerModel endingPlayer =
                MatchManager.Instance.GetPlayerById(TurnModel.Instance.CurrentTurnPlayerId.Value);
            if (endingPlayer != null) {
                endingPlayer.IncreaseMaxMana(BattleConstants.MaxManaGrowthPerTurn);
            }

            // 2. 상대방으로 턴 플레이어 ID 교체
            TurnModel.Instance.CurrentTurnPlayerId.Value =
                (TurnModel.Instance.CurrentTurnPlayerId.Value == TurnModel.Instance.HostId.Value)
                    ? TurnModel.Instance.GuestId.Value
                    : TurnModel.Instance.HostId.Value;

            // 3. 새로운 플레이어의 턴 시작 (Draw 페이즈)
            ServerSetPhase(GamePhase.Draw);
        }

        private System.Collections.IEnumerator WaitAndInjectUIData() {
            // 1. 비동기로 띄운 UI 싱글톤이 씬에 완전히 올라올 때까지 대기
            while (PlayerUI.Instance == null || EnemyUI.Instance == null) {
                yield return null;
            }

            // 2. 인스턴스가 확인되면 안전하게 로컬 및 적 데이터 주입
            NetworkObject localPlayerObj = NetworkManager.Singleton.SpawnManager.GetLocalPlayerObject();
            if (localPlayerObj != null) {
                PlayerController myController = localPlayerObj.GetComponent<PlayerController>();
                PlayerUI.Instance.ReceiveData(myController);
            }

            PlayerController enemyController = FindEnemyController();
            if (enemyController != null) {
                EnemyUI.Instance.ReceiveData(enemyController);
            }
            ReportPhaseReadyServerRpc(GamePhase.Draw);
        }

        private PlayerController FindEnemyController() {
            foreach (var player in PlayerModel.SpawnedPlayers) {
                if (!player.IsOwner) {
                    return player.GetComponent<PlayerController>();
                }
            }

            Debug.LogError("[PhaseManager] 적 플레이어를 찾을 수 없습니다!");
            return null;
        }

        // [클라이언트 -> 서버] "나 해당 페이즈 연출(로딩) 다 끝났어!"
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        public void ReportPhaseReadyServerRpc(GamePhase currentPhase, RpcParams rpcParams = default) {
            // 현재 페이즈와 보고된 페이즈가 다르면 무시 (비정상 통신 방어)
            if (TurnModel.Instance.CurrentPhase.Value != currentPhase) return;

            ulong senderId = rpcParams.Receive.SenderClientId;
            if (senderId != TurnModel.Instance.HostId.Value && senderId != TurnModel.Instance.GuestId.Value) return;
            phaseReadyPlayers.Add(senderId);

            // 🌟 양쪽 모두 연출/로딩이 끝났다고 보고했다면?
            if (phaseReadyPlayers.Count == 2) {
                phaseReadyPlayers.Clear(); // 다음 페이즈를 위해 명단 초기화

                // Draw 페이즈 완료 보고가 모였으니, 진짜 Select 페이즈로 전환!
                if (currentPhase == GamePhase.Draw) {
                    Debug.Log("[Server] 양측 Draw 로딩 완료. Select 페이즈로 진입합니다.");
                    TurnModel.Instance.CurrentPhase.Value = GamePhase.Select;
                }
            }
        }


        public void StartSpell(List<PlayableCard> selectedCards) {
            var payload = SpellController.Instance.InitSpell(selectedCards);
            if (payload == null) return;
            RequestStartIncantationServerRpc();
            UILoader.Instance.HideUI(UIKeys.Ingame_FullScreen);
            UILoader.Instance.ShowUI(UIKeys.Spell_FullScreen, payload);
        }

        public void DoneEval(TaskStatusResponse evalResult) {
            CommonUIController.Instance.DoneLoading();
            
            UILoader.Instance.ShowUI(UIKeys.SpellResult_FullScreen, evalResult);
        }

        // ========================================================
        // 🛡️ NGO 철칙 적용: 페이즈 전환 중앙 통제 시스템
        // ========================================================

        #region 1. Client -> Server Requests (클라이언트의 페이즈 전환 요청)

        // 클라이언트는 임의의 페이즈로 점프할 수 없고, 의도(영창 시작/턴 종료)만 요청할 수 있습니다.
        // 서버는 요청자가 턴 플레이어인지, 현재 페이즈에서 허용된 전환인지 확인합니다.

        // [클라이언트 -> 서버] "카드 선택을 마쳤으니 영창을 시작하겠습니다"
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        public void RequestStartIncantationServerRpc(RpcParams rpcParams = default) {
            TryClientPhaseTransition(rpcParams.Receive.SenderClientId, GamePhase.Incantation);
        }

        // [클라이언트 -> 서버] "턴을 종료하겠습니다"
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        public void RequestEndTurnServerRpc(RpcParams rpcParams = default) {
            TryClientPhaseTransition(rpcParams.Receive.SenderClientId, GamePhase.End);
        }

        private void TryClientPhaseTransition(ulong senderId, GamePhase targetPhase) {
            if (TurnModel.Instance.CurrentTurnPlayerId.Value != senderId) {
                Debug.LogWarning($"[Server] 턴 플레이어가 아닌 클라이언트({senderId})의 {targetPhase} 전환 요청 거부.");
                return;
            }

            GamePhase current = TurnModel.Instance.CurrentPhase.Value;
            if (!PhaseFlow.IsClientRequestAllowed(current, targetPhase)) {
                Debug.LogWarning($"[Server] {current} 단계에서는 {targetPhase}(으)로 전환할 수 없습니다. (요청자: {senderId})");
                return;
            }

            ServerSetPhase(targetPhase);
        }

        #endregion


        #region 2. Server-Only Phase Controls (서버 단독 페이즈 제어)

        // [서버 전용] "다음 페이즈로 넘기기" 트리거
        public void ServerAdvancePhase() {
            if (!IsServer) return;
            AdvancePhaseLogic();
        }

        // [서버 전용] "특정 페이즈로 가기" 강제 실행 (모든 .Value 수정은 여기서만 일어납니다)
        public void ServerSetPhase(GamePhase newPhase) {
            if (!IsServer) return;
            
            GamePhase oldPhase = TurnModel.Instance.CurrentPhase.Value;
            if (oldPhase == newPhase) return; // 중복 호출 방지

            Debug.Log($"[Server] 🔄 페이즈 전환: {oldPhase} -> {newPhase}");
            TurnModel.Instance.CurrentPhase.Value = newPhase;
        }

        // [서버 전용] 페이즈 순서 연산 및 전환 내부 로직
        private void AdvancePhaseLogic() {
            if (!IsServer) return;

            GamePhase currentPhase = TurnModel.Instance.CurrentPhase.Value;
            GamePhase? nextPhase = PhaseFlow.GetNextPhase(currentPhase, CheckGameEndCondition());

            if (nextPhase == null) {
                ExecuteEndPhaseLogic(); // End 단계: 턴 교대 처리
                return;
            }

            ServerSetPhase(nextPhase.Value);
        }
        private bool CheckGameEndCondition() {

            PlayerModel host = MatchManager.Instance.GetPlayerById(TurnModel.Instance.HostId.Value);
            PlayerModel guest = MatchManager.Instance.GetPlayerById(TurnModel.Instance.GuestId.Value);

            if (host == null || guest == null) return false;

            return host.CurrentHealth.Value <= 0 || guest.CurrentHealth.Value <= 0;
        }
        private GameEndType DetermineMyGameResult() {
            // 1. 호스트와 게스트의 플레이어 모델을 가져옵니다.
            PlayerModel host = MatchManager.Instance.GetPlayerById(TurnModel.Instance.HostId.Value);
            PlayerModel guest = MatchManager.Instance.GetPlayerById(TurnModel.Instance.GuestId.Value);

            // 예외 방어 (씬에서 플레이어를 못 찾은 경우)
            if (host == null || guest == null) return GameEndType.Lose; 

            // 🌟 2. 기획하신 핵심 로직: 호스트 체력 - 게스트 체력
            int hpDifference = host.CurrentHealth.Value - guest.CurrentHealth.Value;

            // 3. 내가 현재 호스트인지 게스트인지 판별합니다.
            ulong myId = NetworkManager.Singleton.LocalClientId;
            bool amIHost = myId == TurnModel.Instance.HostId.Value;

            // 4. 차이값에 따라 승/무/패를 결정합니다.
            if (hpDifference == 0) {
                // 차이가 0이면 무승부
                return GameEndType.Draw;
            }
            else if (hpDifference > 0) {
                // 양수(0 초과)면 호스트 승리
                // 내가 호스트라면 Win, 게스트라면 Lose를 반환합니다.
                return amIHost ? GameEndType.Win : GameEndType.Lose;
            }
            else {
                // 음수(0 미만)면 게스트 승리
                // 내가 호스트라면 Lose, 게스트라면 Win을 반환합니다.
                return amIHost ? GameEndType.Lose : GameEndType.Win;
            }
        }

        #endregion
    }

}