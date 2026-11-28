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
        // 📦 임시 기억 변수들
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
        // 🛠️ 1. InitSpell() : 데이터 조립 및 페이로드 반환
        // ==========================================
        public SpellPayload InitSpell(List<PlayableCard> selectedCards) 
        {
            if (MyPlayer == null || EnemyPlayer == null)
            {
                ForceReconnectPlayers();
                
                // 강제 연결을 시도했는데도 null이라면 진짜로 씬에 캐릭터가 없는 심각한 버그 상황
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

            // 페이로드 및 랜덤 지시문 조립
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
        // 🎙️ 2. StartRecording() : 마이크 녹음 시작 (재시도 시 반복 호출됨)
        // ==========================================
        public void StartRecording()
        {
            Debug.Log("[SpellController] 2. 영창 녹음 시작!");
            SoundManager.Instance.StartRecording();
        }

        // ==========================================
        // ⏹️ 3. EndRecording() : 녹음 종료, 서버 전송 및 평가 대기
        // ==========================================
        public async Task EndRecording() 
        {
            Debug.Log("[SpellController] 3. 영창 녹음 종료. 서버 전송 시작...");
            CommonUIController.Instance.ShowLoading();

            // 1. 녹음 데이터 추출
            byte[] myWavData = SoundManager.Instance.StopRecording();

            LastRecordedClip = CreateClipFromWavBytes(myWavData);
            if (LastRecordedClip != null)
            {
                Debug.Log("[SpellController] 방금 녹음한 WAV 데이터를 AudioClip으로 변환 보관 완료.");
            }

            if (SoundManager.Instance.IsAudioSilent(LastRecordedClip, 0.04f))
            {
                Debug.LogWarning("[SpellController] 🛑 녹음된 목소리가 감지되지 않았습니다. 서버 전송을 취소합니다.");
                
                await Task.Delay(2000);
                CommonUIController.Instance.DoneLoading();
                CommonUIController.Instance.ShowRedAlert("목소리가 작습니다. 다시 녹음해주세요");
                return; 
            }

            // 2. 단어 리스트 추출
            List<string> selectedWordNames = new List<string>();
            foreach(var card in currentSelectedCards) 
            {
                selectedWordNames.Add(card.uiData.wordName);
            } 

            // 3. 웹 서버로 전송 (URL과 TaskID 확보)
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


        public void ClearSpellMemory()
        {
            currentSelectedCards?.Clear();
            currentSelectedCardIds?.Clear();
            
            currentPayload = null;
            currentAudioUrl = string.Empty;
            currentTaskId = string.Empty;

            // 🌟 오디오 클립은 참조만 끊는게 아니라 파괴해서 메모리를 환원합니다.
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

        // 서버가 명령하면 모든 클라이언트(Host, Guest)가 각자의 메모리를 비우는 통신 함수
        [Rpc(SendTo.Everyone)]
        private void ClearSpellMemoryClientRpc()
        {
            ClearSpellMemory();
        }

        #endregion

         #region 음성 파일 제어 로직

        // ==========================================
        // ⬇️ 4. DownloadAudio() : URL에서 오디오 다운로드 (재시도 불필요)
        // ==========================================
        public async Task DownloadAudio(string audioUrl)
        {
            Debug.Log($"[SpellController] 4. 오디오 다운로드 시작: {audioUrl}");
            
            // 🌟 핵심: 재녹음으로 인해 이미 다운받은 파일이 있다면 메모리에서 날려버립니다 (메모리 누수 방지)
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
                        // 🌟 Error 대신 Warning으로 변경하여 흐름이 끊기지 않게 유도
                        Debug.LogWarning($"[SpellController] 오디오 다운로드 통신 실패 (무시됨): {www.error}");
                        downloadedClip = AudioClip.Create("DummySilentClip", 44100, 1, 44100, false);
                    }
                }
            }
            catch (Exception e)
            {
                // 🌟 예상치 못한 크래시나 타임아웃 예외를 안전하게 삼킴
                Debug.LogWarning($"[SpellController] 오디오 다운로드 중 예외 발생 (무시됨): {e.Message}");
                downloadedClip = AudioClip.Create("DummySilentClip", 44100, 1, 44100, false);
            }
        }

       
        // ==========================================
        // 🔊 5. PlayVoice() : 다운로드된 음성 재생 (재시도 불필요)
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
            
            // 기존에 만들어둔 VoiceManager의 스피커를 활용하여 재생합니다. todo: 음성 연결해야 함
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

        public void PlayRecordedAudio()
        {
            if (LastRecordedClip != null)
            {
                audioSource.clip = LastRecordedClip;
                
                // 🌟 재생 직전에 VoiceManager의 현재 볼륨 세팅값을 긁어와서 적용합니다.
                // (VoiceManager의 실제 변수명이나 함수명으로 바꿔주세요)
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
            // 발송자가 Host면 Guest에게, Guest면 Host에게 보낼 타겟 ID 설정
            ulong targetClientId = (senderId == TurnModel.Instance.HostId.Value) ? TurnModel.Instance.GuestId.Value : TurnModel.Instance.HostId.Value;

            // 타겟(상대방) 클라이언트에게만 다운로드 명령 하달
            DownloadAudioClientRpc(audioUrl, RpcTarget.Single(targetClientId, RpcTargetUse.Temp));
        }

        [Rpc(SendTo.SpecifiedInParams)]
        private void DownloadAudioClientRpc(string audioUrl, RpcParams rpcParams = default)
        {
            Debug.Log($"[Client] 📥 상대방의 (재)녹음 오디오 URL 수신! 백그라운드 다운로드 시작...");
            
            // 수신받은 URL로 오디오를 몰래 다운로드해둡니다. (재생은 아직 안 함!)
            _ = DownloadAudio(audioUrl);
        }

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
        // 🌐 게임 서버(Netcode) 로직 : 확정된 마법을 전송하고 발동 (기존 로직 유지)
        // =========================================================================
        #region RPC 및 턴 제어 로직

        // 확정(최종 제출) 시 UI에서 호출할 임시 래퍼 함수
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
                PlayRecordedAudio(); // 내가 영창자면 로컬 원본 재생
            }
            else
            {
                PlayVoice(); // 내가 상대방이면 다운로드된 파일 재생
            }
            StartCoroutine(HidePopupRoutine(audioLength));
        }
        private IEnumerator HidePopupRoutine(float delayTime)
        {
            // 정확히 오디오가 끝날 때쯤 팝업이 닫힙니다.
            yield return new WaitForSeconds(delayTime);
            Debug.Log("[Client] 음성 재생 완료. 팝업 연출 종료!");
            SoundManager.Instance.ToggleBGM();
            UILoader.Instance.HideUI(UIKeys.SpellActive_FullScreen);
        }

        private IEnumerator ExecuteBattleRoutine(SpellPayload payload, PlayerModel caster, float finalScore, float audioLength)
        {
            // ⏳ 연출 대기: 보라색 팝업 창이 떠서 글자가 보여지고 음성이 재생되는 시간만큼 대기 (3.5초)
            yield return new WaitForSeconds(audioLength);

            // 💥 검증된 진짜 점수를 배율로 변환하여 데미지 최종 판정 및 실행!
            float scoreMultiplier = CalculateMultiplierFromScore(finalScore); 
            foreach (var command in payload.Commands) 
            {
                yield return StartCoroutine(command.ExecuteRoutine(scoreMultiplier, this));
            }
            
            // 무덤 이동 후처리 (손패 제거는 제출 검증 시점에 이미 수행됨)
            AfterExecutingAllCards(payload, caster);

            yield return new WaitForSeconds(BattleConstants.PostSpellDelaySeconds);

            // 양쪽 클라이언트 오디오 메모리 등 청소
            ClearSpellMemoryClientRpc();
            isResolvingSpell = false;

            // 턴 즉시 종료 효과가 있었다면 End로, 아니면 정상 흐름(Select 또는 EndGame)으로 진행
            if (payload.EndTurnRequested) PhaseManager.Instance.ServerSetPhase(GamePhase.End);
            else PhaseManager.Instance.ServerAdvancePhase();
        }

        private float CalculateMultiplierFromScore(float score)
        {
            // return Mathf.Clamp(score / 100f, 0.1f, 1.5f);
            return 1f;
        }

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

            // 🚨 실패 원인 1: 게스트 씬에 VFX 매니저가 없을 경우
            if (Managers.VFX.BattleVFXManager.Instance == null) {
                Debug.LogError("[Client] 🚨 BattleVFXManager.Instance가 null입니다! 게스트 씬에 매니저가 있는지 확인하세요.");
                return;
            }

            // 🚨 실패 원인 2: 타겟 플레이어 모델을 못 찾는 경우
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