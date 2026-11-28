using System;
using Unity.Netcode;
using UnityEngine;

namespace Models.TurnModel
{
    public class TurnModel : NetworkBehaviour
    {
        public static TurnModel Instance { get; private set; }

        // ⚠️ 선언 순서 주의: 같은 틱에 바뀐 NetworkVariable은 선언 순서대로 클라이언트에 적용됩니다.
        // 서버는 항상 CurrentTurnPlayerId를 먼저 바꾼 뒤 CurrentPhase를 바꾸므로,
        // CurrentPhase.OnValueChanged 시점에 클라이언트가 새 턴 플레이어를 보려면 이 순서를 유지해야 합니다.
        public NetworkVariable<ulong> CurrentTurnPlayerId = new NetworkVariable<ulong>(0);
        public NetworkVariable<GamePhase> CurrentPhase = new NetworkVariable<GamePhase>(GamePhase.Wait);

        [Header("NGO상 플레이어 아이디")]
        public NetworkVariable<ulong> HostId = new NetworkVariable<ulong>();
        public NetworkVariable<ulong> GuestId = new NetworkVariable<ulong>();

        public NetworkVariable<ulong> FirstPlayerId = new NetworkVariable<ulong>(0); // 선공 플레이어


        // UI 등 로컬 구독자용 이벤트: (새 페이즈, 내 턴 여부)
        public event Action<GamePhase, bool> OnPhaseChangedEvent;

        private void Awake()
        {
            if (Instance == null) 
            {
                Instance = this;
            }
            else 
            {
                Destroy(gameObject);
            }
        }

        public override void OnNetworkSpawn()
        {
            CurrentPhase.OnValueChanged += RaisePhaseChanged;
        }

        public override void OnNetworkDespawn()
        {
            CurrentPhase.OnValueChanged -= RaisePhaseChanged;
        }

        private void RaisePhaseChanged(GamePhase oldPhase, GamePhase newPhase)
        {
            bool isMyTurn = NetworkManager.Singleton.LocalClientId == CurrentTurnPlayerId.Value;
            OnPhaseChangedEvent?.Invoke(newPhase, isMyTurn);
        }
    }
}
