using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using Unity.Netcode;
using Models.TurnModel;
using Models.PlayerModels;
using Models.CardDatabases;
using Cards.PlayableCards;
using Models.SpellPayloads;
using DefaultNamespace;
using Managers.VoiceManagers;
using Cards.CardUIDatas;
using Models.Networks;
using System;
using SpellBattle.Core;
using SpellBattle.Core.Audio;
using SpellBattle.Core.Rules;
using Models.EffectCommands;

namespace Controllers.SpellControllers
{
    public class SpellController : NetworkBehaviour, IBattleEffectPresenter
    {
        public static SpellController Instance { get; private set; }
        
        [Header("시도 횟수")]
        public int maxAttempts = BattleConstants.EvaluationPollAttempts;
        [Header("배틀 씬 진짜 메인 카메라")]
        public Camera BattleMainCamera;

        
        [Header("연결된 플레이어 모델")]
        public PlayerModel MyPlayer;
        public PlayerModel EnemyPlayer;

        // ==========================================
        // 진행 중인 주문의 상태 (ClearSpellMemory에서 초기화)
        // ==========================================
        private List<PlayableCard> currentSelectedCards;
        private List<int> currentSelectedCardIds;
        private SpellPayload currentPayload;
        
        private string currentAudioUrl;
        private string currentTaskId;
        private AudioClip downloadedClip;

        [Header("녹음 데이터 보관")]
        public AudioClip LastRecordedClip { get; private set; } // 방금 녹음한 원본/크롭된 오디오 클립
        public AudioSource audioSource; // 재생을 담당할 컴포넌트
        private float currentAudioLength = BattleConstants.DefaultSpellPopupSeconds;

        [Header("자동 캐싱 설정")]
        private Coroutine cacheCoroutine;
        private readonly float cacheInterval = 3.0f;

        public void Awake() 
        {
            if (Instance == null) Instance = this;
            else Destroy(gameObject);

            PlayerModel.OnPlayerSpawned += HandlePlayerSpawned;
            PlayerModel.OnPlayerDespawned += HandlePlayerDespawned;
            PlayerModel.OnPhaseVisualEffect += HandlePhaseVisualEffect;
            if (audioSource == null) 
            {
                audioSource = gameObject.AddComponent<AudioSource>();
            }
        }
      

        private void Start() 
        {

        }

        public override void OnDestroy() 
        {
            PlayerModel.OnPlayerSpawned -= HandlePlayerSpawned;
            PlayerModel.OnPlayerDespawned -= HandlePlayerDespawned;
            PlayerModel.OnPhaseVisualEffect -= HandlePhaseVisualEffect;
            if (cacheCoroutine != null) StopCoroutine(cacheCoroutine);
            base.OnDestroy();
        }

        // 턴 종료 발화 피해 등 PlayerModel이 요청한 페이즈 연출 (서버에서만 발생)
        private void HandlePhaseVisualEffect(PlayerModel target, VFXType vfxType, StatusType statusType)
        {
            if (!IsServer) return;
            IEnumerator routine = PlayEffect(vfxType, statusType, target);
            if (routine != null) StartCoroutine(routine);
        }

        private void HandlePlayerSpawned(PlayerModel spawnedPlayer) {
            
            if (spawnedPlayer.IsOwner) {
                MyPlayer = spawnedPlayer;
                Debug.Log("[SpellController] 내 캐릭터 스폰 감지 완료! 자동 연결됨.");
            } 
            else {
                EnemyPlayer = spawnedPlayer;
                Debug.Log("[SpellController] 적 캐릭터 스폰 감지 완료! 자동 연결됨.");
            }
        }
        private void HandlePlayerDespawned(PlayerModel despawnedPlayer) {
            if (despawnedPlayer.IsOwner) {
                MyPlayer = null;
                Debug.LogWarning("[SpellController] 내 캐릭터 연결 끊김(Despawn) 감지. 참조를 비웁니다.");
            } 
            else {
                EnemyPlayer = null;
                Debug.LogWarning("[SpellController] 적 캐릭터 연결 끊김(Despawn) 감지. 참조를 비웁니다.");
            }
        }

        #region 1~5단계 영창 및 통신 라이프사이클

        // ==========================================
        // 1. InitSpell() : 선택 카드로 페이로드 조립
        // ==========================================
        /// <summary>
        /// [클라이언트] 선택한 카드 ID를 기록하고, 랜덤 컨셉/선주문과 카드 단어로
        /// 영창 UI에 표시할 SpellPayload를 만든다. (실제 효과 계산은 서버에서 다시 수행)
        /// </summary>
        public SpellPayload InitSpell(List<PlayableCard> selectedCards)
        {
            if (MyPlayer == null || EnemyPlayer == null)
            {
                ForceReconnectPlayers();

                // 재탐색 후에도 없으면 스폰 지연/파괴 상황이므로 영창을 취소
                if (MyPlayer == null || EnemyPlayer == null)
                {
                    Debug.LogError("[SpellController] 🚨 씬에서 플레이어를 찾을 수 없어 영창을 취소합니다! (스폰 지연 또는 파괴됨)");
                    return null;
                }
            }

            currentSelectedCards = selectedCards;
            currentSelectedCardIds = new List<int>();

            foreach (var card in selectedCards) 
            {
                currentSelectedCardIds.Add(card.Id);
            }

            // 이번 영창의 연기 컨셉과 필수 선주문을 랜덤 배정
            currentPayload = new SpellPayload();
            var randomIncantation = Managers.IncantationManager.Instance.GetRandomIncantation();
            
            currentPayload.EvalData.Concept = randomIncantation.concept;
            currentPayload.EvalData.RequiredPrefix = randomIncantation.prefix;

            foreach (var card in currentSelectedCards) 
            {
                card.AddToPayload(currentPayload, MyPlayer, EnemyPlayer);
            }
            
            Debug.Log("[SpellController] 1. 스펠 초기화 및 페이로드 조립 완료.");
            return currentPayload;
        }

        // 스폰 이벤트를 놓쳐 참조가 비었을 때 스폰된 플레이어 목록에서 복구하는 폴백
        public void ForceReconnectPlayers()
        {
            Debug.LogWarning("[SpellController] 🚨 플레이어 연결 끊김 감지! 스폰된 플레이어 목록에서 재연결을 시도합니다.");
            
            foreach (var player in PlayerModel.SpawnedPlayers)
            {
                if (player.IsOwner) MyPlayer = player;
                else EnemyPlayer = player;
            }
        }


        // ==========================================
        // 2. StartRecording() : 마이크 녹음 시작 (재녹음 시 반복 호출)
        // ==========================================
        public void StartRecording()
        {
            Debug.Log("[SpellController] 2. 영창 녹음 시작!");
            SoundManager.Instance.StartRecording();
        }

        // ==========================================
        // 3. EndRecording() : 녹음 종료 → 평가 서버 업로드 → 결과 폴링
        // ==========================================
        public async Task EndRecording()
        {
            Debug.Log("[SpellController] 3. 영창 녹음 종료. 서버 전송 시작...");
            CommonUIController.Instance.ShowLoading();

            // 3-1. 녹음 데이터 추출 및 로컬 재생용 클립 보관
            byte[] myWavData = SoundManager.Instance.StopRecording();

            LastRecordedClip = CreateClipFromWavBytes(myWavData);
            if (LastRecordedClip != null)
            {
                Debug.Log("[SpellController] 방금 녹음한 WAV 데이터를 AudioClip으로 변환 보관 완료.");
            }

            // 3-2. 무음이면 불필요한 AI 평가 요청을 보내지 않고 재녹음 유도
            if (SoundManager.Instance.IsAudioSilent(LastRecordedClip, 0.04f))
            {
                Debug.LogWarning("[SpellController] 🛑 녹음된 목소리가 감지되지 않았습니다. 서버 전송을 취소합니다.");
                
                await Task.Delay(2000);
                CommonUIController.Instance.DoneLoading();
                CommonUIController.Instance.ShowRedAlert("목소리가 작습니다. 다시 녹음해주세요");
                return; 
            }

            // 3-3. 평가에 필요한 카드 단어 목록 구성
            List<string> selectedWordNames = new List<string>();
            foreach(var card in currentSelectedCards) 
            {
                selectedWordNames.Add(card.uiData.wordName);
            } 

            // 3-4. 평가 서버 업로드 (음성 URL과 평가 TaskID 수신)
            var uploadResult = await WebServerModel.Instance.UploadVoiceAsync(
                myWavData, 
                Managers.LocalDataManagers.LocalDataManager.Instance.userId,
                currentPayload.EvalData.Concept, 
                currentPayload.EvalData.RequiredPrefix, 
                selectedWordNames
            );
            
            TaskStatusResponse evalResult;
            if (uploadResult == null || string.IsNullOrEmpty(uploadResult.taskId))
            {
                Debug.LogError("[SpellController] 서버 업로드 실패.");
                currentAudioUrl = string.Empty;
                currentTaskId = string.Empty;
                evalResult = TaskStatusResponse.Failed("업로드 실패");
            }
            else
            {
                currentAudioUrl = uploadResult.audioUrl;
                currentTaskId = uploadResult.taskId;

                Debug.Log($"[SpellController] 서버 업로드 성공. TaskID: {currentTaskId}, 음성 url {currentAudioUrl}");
                // 상대가 발동 시점에 바로 재생할 수 있도록 음성을 미리 내려받게 한다.
                ShareAudioUrlServerRpc(currentAudioUrl);

                evalResult = await WebServerModel.Instance.PollEvaluationResultAsync(currentTaskId, maxAttempts);
            }

            // 채점에 실패해도 게임이 멈추지 않도록 결과 화면은 띄우되, 만점이 아닌 0점으로 처리합니다.
            // (결과 화면에서 다시 녹음하거나 그대로 시전할 수 있음)
            if (!evalResult.IsCompleted)
            {
                Debug.LogWarning($"[SpellController] 채점 실패: {evalResult.message}");
                CommonUIController.Instance.ShowRedAlert("영창 채점에 실패했습니다. 다시 녹음하거나 0점으로 시전할 수 있습니다.");
            }

            // 5. 평가가 완료되면 PhaseManager 호출
            PhaseManager.Instance.DoneEval(evalResult);
        }
        // 16bit PCM WAV 바이트 배열을 AudioClip으로 변환 (표준 44바이트 헤더 가정)
        private AudioClip CreateClipFromWavBytes(byte[] wavData)
        {
            if (!WavUtility.TryDecodePcm16(wavData, out float[] samples, out int channels, out int frequency) || samples.Length == 0)
            {
                return null;
            }

            AudioClip clip = AudioClip.Create("MyRecordedVoice", samples.Length / channels, channels, frequency, false);
            clip.SetData(samples, 0);
            return clip;
        }


        // 주문 1회가 끝난 뒤 상태와 오디오 리소스를 정리
        public void ClearSpellMemory()
        {
            currentSelectedCards?.Clear();
            currentSelectedCardIds?.Clear();
            
            currentPayload = null;
            currentAudioUrl = string.Empty;
            currentTaskId = string.Empty;

            // 런타임 생성 AudioClip은 GC 대상이 아니므로 명시적으로 Destroy
            if (downloadedClip != null)
            {
                Destroy(downloadedClip);
                downloadedClip = null;
            }
            if (LastRecordedClip != null)
            {
                Destroy(LastRecordedClip);
                LastRecordedClip = null;
            }
            currentAudioLength = BattleConstants.DefaultSpellPopupSeconds;

            Debug.Log("[SpellController] 🧹 영창 및 마법 데이터 초기화 완료. 다음 턴 준비!");
        }

        // [서버 → 전체] 양측 클라이언트의 주문 상태 정리
        [Rpc(SendTo.Everyone)]
        private void ClearSpellMemoryClientRpc()
        {
            ClearSpellMemory();
        }

        #endregion

         #region 음성 파일 제어 로직

        // ==========================================
        // 4. DownloadAudio() : 상대 영창 음성 사전 다운로드
        // ==========================================
        public async Task DownloadAudio(string audioUrl)
        {
            Debug.Log($"[SpellController] 4. 오디오 다운로드 시작: {audioUrl}");

            // 상대가 재녹음하면 URL이 다시 오므로 이전 클립을 해제해 누수 방지
            if (downloadedClip != null)
            {
                Destroy(downloadedClip);
                downloadedClip = null;
            }

            try
            {
                using (UnityWebRequest www = UnityWebRequestMultimedia.GetAudioClip(audioUrl, AudioType.WAV))
                {
                    var operation = www.SendWebRequest();
                    while (!operation.isDone) await Task.Yield();

                    if (www.result == UnityWebRequest.Result.Success)
                    {
                        downloadedClip = DownloadHandlerAudioClip.GetContent(www);
                        Debug.Log("[SpellController] 오디오 백그라운드 다운로드(덮어쓰기) 완료 준비 대기!");
                    }
                    else
                    {
                        // 다운로드 실패가 게임 진행을 막지 않도록 무음 클립으로 대체
                        Debug.LogWarning($"[SpellController] 오디오 다운로드 통신 실패 (무시됨): {www.error}");
                        downloadedClip = AudioClip.Create("DummySilentClip", 44100, 1, 44100, false);
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[SpellController] 오디오 다운로드 중 예외 발생 (무시됨): {e.Message}");
                downloadedClip = AudioClip.Create("DummySilentClip", 44100, 1, 44100, false);
            }
        }

       
        // ==========================================
        // 5. PlayVoice() : 상대 측에서 다운로드한 영창 음성 재생
        // ==========================================
        public void PlayVoice()
        {
            UILoader.Instance.HideUI(UIKeys.Ingame_FullScreen);
            if (downloadedClip == null)
            {
                Debug.LogWarning("[SpellController] 재생할 오디오 클립이 없습니다.");
                return;
            }

            Debug.Log("[SpellController] 5. 상대방에게 음성 재생 시작.");
            
            // 출력 볼륨은 옵션에서 설정한 SoundManager 값을 따름
            if (SoundManager.Instance.testAudioSource != null)
            {
                audioSource.clip = downloadedClip;
                if (SoundManager.Instance != null)
                {
                    audioSource.volume = SoundManager.Instance.outputVolume;
                }
                audioSource.Play();
            }
        }

        // 영창자 측: 서버를 거치지 않고 로컬에 보관한 녹음본을 재생
        public void PlayRecordedAudio()
        {
            if (LastRecordedClip != null)
            {
                audioSource.clip = LastRecordedClip;

                if (SoundManager.Instance != null)
                {
                    audioSource.volume = SoundManager.Instance.outputVolume;
                }

                audioSource.Play();
                Debug.Log("[SpellController] 보관된 녹음 파일을 설정된 볼륨으로 재생합니다.");
            }
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void ShareAudioUrlServerRpc(string audioUrl, RpcParams rpcParams = default)
        {
            ulong senderId = rpcParams.Receive.SenderClientId;
            // 발신자의 상대 클라이언트에게만 다운로드 지시
            ulong targetClientId = (senderId == TurnModel.Instance.HostId.Value) ? TurnModel.Instance.GuestId.Value : TurnModel.Instance.HostId.Value;

            DownloadAudioClientRpc(audioUrl, RpcTarget.Single(targetClientId, RpcTargetUse.Temp));
        }

        [Rpc(SendTo.SpecifiedInParams)]
        private void DownloadAudioClientRpc(string audioUrl, RpcParams rpcParams = default)
        {
            Debug.Log($"[Client] 📥 상대방의 (재)녹음 오디오 URL 수신! 백그라운드 다운로드 시작...");
            
            // 재생은 주문 확정 후 ShowIncantationPopupClientRpc에서 수행
            _ = DownloadAudio(audioUrl);
        }

        // 녹음 끝부분의 무음 구간을 제외한 실제 발화 길이(초)를 구한다. 발동 연출 시간 산정에 사용
        private float GetActualSpeechLength(AudioClip clip)
        {
            if (clip == null) return BattleConstants.MinSpellPopupSeconds;
            
            float[] samples = new float[clip.samples * clip.channels];
            clip.GetData(samples, 0);

            // 뒤에서부터 유효한 소리가 있는 마지막 지점을 찾아 초 단위로 변환
            int lastSpokenSample = Mathf.Max(0, AudioAnalysis.LastAudibleSampleIndex(samples, 0.02f));
            return (float)lastSpokenSample / (clip.frequency * clip.channels);
        }
        #endregion

        // =========================================================================
        // 주문 확정 이후의 서버 권한 로직 (검증 → 발동 → 정리)
        // =========================================================================
        #region RPC 및 턴 제어 로직

        // [클라이언트] 결과 화면에서 '확정' 시 호출. 연출 시간을 실제 발화 길이에 맞춰 서버에 제출
        public void SubmitConfirmedSpell()
        {
            if (currentSelectedCardIds == null || currentSelectedCardIds.Count == 0)
            {
                Debug.LogWarning("[SpellController] 제출할 카드가 없습니다.");
                return;
            }

            if (LastRecordedClip != null) 
            {
                float trueLength = GetActualSpeechLength(LastRecordedClip);
                currentAudioLength = Mathf.Clamp(trueLength + 0.5f, BattleConstants.MinSpellPopupSeconds, BattleConstants.MaxSpellPopupSeconds);
                Debug.Log($"[SpellController] 내 오디오 클립 길이 측정 완료: {currentAudioLength}초");
            }
            // 코스트는 서버가 카드 데이터로 직접 계산하므로 보내지 않습니다.
            SubmitSpellServerRpc(currentSelectedCardIds.ToArray(), currentTaskId ?? string.Empty, currentAudioLength);
        }

        // [서버 전용] 한 번에 하나의 주문만 처리 (중복 제출 방지)
        private bool isResolvingSpell;

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void SubmitSpellServerRpc(int[] cardIds, string taskId, float audioLength, RpcParams rpcParams = default)
        {
            ulong senderId = rpcParams.Receive.SenderClientId;

            if (!TryValidateSpell(senderId, cardIds, out PlayerModel caster, out int totalCost, out string rejectReason))
            {
                Debug.LogWarning($"[Server] 🛡️ 플레이어 {senderId}의 주문 거부: {rejectReason}");
                NotifySpellRejectedClientRpc(rejectReason, RpcTarget.Single(senderId, RpcTargetUse.Temp));
                return;
            }

            // 검증 통과: 마나 차감 후, 시전 중인 카드는 즉시 손패에서 빼서 효과 처리 중 버려지거나 재사용되지 않게 함
            caster.TryUseMana(totalCost);
            foreach (int id in cardIds) caster.Hand.RemoveCardFromServerHand(id);

            isResolvingSpell = true;
            float clampedLength = Mathf.Clamp(audioLength, BattleConstants.MinSpellPopupSeconds, BattleConstants.MaxSpellPopupSeconds);
            _ = ExecuteSpellVerificationAndBattleAsync(cardIds, taskId, caster, senderId, clampedLength);
        }

        private bool TryValidateSpell(ulong senderId, int[] cardIds, out PlayerModel caster, out int totalCost, out string reason)
        {
            caster = MatchManager.Instance.GetPlayerById(senderId);
            totalCost = 0;

            bool allCardsExist = cardIds != null;
            if (cardIds != null)
            {
                foreach (int id in cardIds)
                {
                    var card = CardDatabase.Instance.GetCardById(id);
                    if (card == null) { allCardsExist = false; break; }
                    totalCost += card.Cost;
                }
            }

            reason = SpellSubmissionRules.GetRejectReason(new SpellSubmission {
                IsResolvingAnotherSpell = isResolvingSpell,
                IsSendersTurn = TurnModel.Instance.CurrentTurnPlayerId.Value == senderId,
                Phase = TurnModel.Instance.CurrentPhase.Value,
                CasterFound = caster != null,
                CardCount = cardIds?.Length ?? 0,
                AllCardsInHand = caster != null && caster.Hand.ServerHandContainsAll(cardIds),
                AllCardsExist = allCardsExist,
                TotalCost = totalCost,
                CasterMana = caster != null ? caster.CurrentMana.Value : 0,
            });
            return reason == null;
        }

        [Rpc(SendTo.SpecifiedInParams)]
        private void NotifySpellRejectedClientRpc(string reason, RpcParams rpcParams = default)
        {
            CommonUIController.Instance.ShowRedAlert(reason);
        }

        private async Task ExecuteSpellVerificationAndBattleAsync(int[] cardIds, string taskId, PlayerModel caster, ulong senderId, float audioLength)
        {
            try
            {
                ulong targetClientId = (senderId == TurnModel.Instance.HostId.Value) ? TurnModel.Instance.GuestId.Value : TurnModel.Instance.HostId.Value;
                PlayerModel target = MatchManager.Instance.GetPlayerById(targetClientId);

                // 서버 전용 페이로드 미리 조립
                SpellPayload serverPayload = new SpellPayload();
                foreach (int id in cardIds) {
                    serverPayload.EnqueuePendingCard(CardDatabase.Instance.GetCardById(id));
                }
                serverPayload.CompileSpell(caster, target);

                // 🌟 [핵심] UI 팝업을 켜기 전, 서버가 직접 웹 서버에서 "해킹이 방지된 진짜 결과"를 가져옵니다.
                TaskStatusResponse evalResult = await WebServerModel.Instance.PollEvaluationResultAsync(taskId, maxAttempts);
                
                // 채점 실패 시 만점이 아닌 최저 점수로 처리합니다.
                string verifiedSentence = evalResult.IsCompleted ? evalResult.Sentence : "알 수 없는 주문의 힘이 발동합니다!";
                float verifiedScore = evalResult.IsCompleted ? evalResult.score : 0f;

                Debug.Log($"[Server] 🛡️ 검증 완료! 진짜 문장: {verifiedSentence}, 진짜 점수: {verifiedScore}");

                // 4. 진짜 데이터를 완벽히 쥐었으므로 배틀 페이즈로 전환 (PhaseManager가 기존 UI들을 청소함)
                PhaseManager.Instance.ServerSetPhase(GamePhase.Battle);

                ShowIncantationPopupClientRpc(verifiedSentence, serverPayload.MainProperty, senderId, audioLength);

                // 6. 팝업 연출 시간 동안 기다렸다가 데미지를 주는 코루틴 작동
                StartCoroutine(ExecuteBattleRoutine(serverPayload, caster, verifiedScore, audioLength));
            }
            catch (Exception e)
            {
                Debug.LogError($"[Server] 주문 처리 중 예외 발생: {e}");
                isResolvingSpell = false;
            }
        }

        [Rpc(SendTo.Everyone)]
        private void ShowIncantationPopupClientRpc(string recognizedSentence, Property property, ulong casterId, float audioLength)
        {
            UILoader.Instance.ShowUI(UIKeys.SpellActive_FullScreen, (recognizedSentence, property));
            SoundManager.Instance.ToggleBGM();
            // 오디오 재생 처리
            if (NetworkManager.Singleton.LocalClientId == casterId)
            {
                PlayRecordedAudio(); // 영창자: 로컬 녹음본
            }
            else
            {
                PlayVoice(); // 상대: 미리 다운로드한 음성
            }
            StartCoroutine(HidePopupRoutine(audioLength));
        }
        private IEnumerator HidePopupRoutine(float delayTime)
        {
            // 음성 재생이 끝나는 시점에 팝업을 닫고 BGM 복구
            yield return new WaitForSeconds(delayTime);
            Debug.Log("[Client] 음성 재생 완료. 팝업 연출 종료!");
            SoundManager.Instance.ToggleBGM();
            UILoader.Instance.HideUI(UIKeys.SpellActive_FullScreen);
        }

        /// <summary>
        /// [서버] 발동 연출(음성 길이)만큼 대기 후, 정렬된 커맨드를 하나씩 순차 실행한다.
        /// 각 커맨드의 VFX가 끝난 뒤 다음 커맨드로 넘어가 효과가 한눈에 구분되도록 한다.
        /// </summary>
        private IEnumerator ExecuteBattleRoutine(SpellPayload payload, PlayerModel caster, float finalScore, float audioLength)
        {
            yield return new WaitForSeconds(audioLength);

            float scoreMultiplier = CalculateMultiplierFromScore(finalScore);
            foreach (var command in payload.Commands)
            {
                yield return StartCoroutine(command.ExecuteRoutine(scoreMultiplier, this));
            }
            
            // 무덤 이동 후처리 (손패 제거는 제출 검증 시점에 이미 수행됨)
            AfterExecutingAllCards(payload, caster);

            yield return new WaitForSeconds(BattleConstants.PostSpellDelaySeconds);

            ClearSpellMemoryClientRpc();
            isResolvingSpell = false;

            // 턴 즉시 종료 효과가 있었다면 End로, 아니면 정상 흐름(Select 또는 EndGame)으로 진행
            if (payload.EndTurnRequested) PhaseManager.Instance.ServerSetPhase(GamePhase.End);
            else PhaseManager.Instance.ServerAdvancePhase();
        }

        // 평가 점수 → 효과 배율 변환. 밸런스 조정 중으로 현재는 배율 1 고정
        private float CalculateMultiplierFromScore(float score)
        {
            // return Mathf.Clamp(score / 100f, 0.1f, 1.5f);
            return 1f;
        }

        // [서버] 주문 후처리: 마지막 사용 속성·속성별 시전 횟수 기록, 사용한 카드를 무덤으로 이동 (덱으로 돌아간 카드 제외)
        private void AfterExecutingAllCards(SpellPayload payload, PlayerModel caster)
        {
            if (!IsServer) return;

            payload.CalculateMainProperty();
            if (payload.MainProperty != Property.None) 
            {
                caster.LastProperty.Value = payload.MainProperty;
            }
            caster.RecordSpellCast(payload.MainProperty);

            foreach (int cardId in payload.UsedCardIds) 
            {
                // 덱으로 되돌아간 카드(침잠 등)는 무덤에 넣지 않음
                if (payload.TryConsumeReturnedToDeck(cardId)) continue;
                caster.Graveyard.AddCardToGraveyard(cardId);
            }
        }

        // [IBattleEffectPresenter] 서버(호스트)에서 커맨드 실행 직전 호출: 게스트에게 RPC로 알리고 호스트 화면에서도 재생
        public IEnumerator PlayEffect(VFXType vfxType, StatusType relatedStatus, PlayerModel target)
        {
            PlayVisualEffectClientRpc(vfxType, relatedStatus, target.NetworkObjectId);
            if (Managers.VFX.BattleVFXManager.Instance == null) return null;
            return Managers.VFX.BattleVFXManager.Instance.PlayVFXRoutine(vfxType, relatedStatus, target);
        }

        [Rpc(SendTo.NotServer)]
        public void PlayVisualEffectClientRpc(Models.EffectCommands.VFXType vfxType, Models.PlayerModels.StatusType relatedStatus, ulong targetNetworkObjectId)
        {
            if (Managers.VFX.BattleVFXManager.Instance == null) {
                Debug.LogError("[Client] 🚨 BattleVFXManager.Instance가 null입니다! 게스트 씬에 매니저가 있는지 확인하세요.");
                return;
            }

            if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(targetNetworkObjectId, out NetworkObject netObj))
            {
                PlayerModel targetPlayer = netObj.GetComponent<PlayerModel>();
                if (targetPlayer != null)
                {
                    Debug.Log($"[Client] 🎬 넷코드 수신 성공! {targetPlayer.gameObject.name}에게 {vfxType} 연출을 재생합니다!");
                    StartCoroutine(Managers.VFX.BattleVFXManager.Instance.PlayVFXRoutine(vfxType, relatedStatus, targetPlayer));
                }
                else
                {
                    Debug.LogError("[Client] 🚨 NetworkObject를 찾았으나 PlayerModel 컴포넌트가 없습니다!");
                }
            }
            else
            {
                Debug.LogError($"[Client] 🚨 ID가 {targetNetworkObjectId}인 대상을 씬에서 찾을 수 없습니다!");
            }
        }

        


        #endregion
    }
}