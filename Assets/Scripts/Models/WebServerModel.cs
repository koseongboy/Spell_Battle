using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace Models.Networks
{
    // ==========================================
    // 📦 1. 웹 서버로 보낼 메타데이터 규격 
    // ==========================================
    [Serializable]
    public class VoiceMetadata
    {
        public string userId;
        public string concept;
        public string prefix;
        public List<string> wordNames; 
    }
    
    // ==========================================
    // 📦 2. 서버 응답 데이터 규격
    // ==========================================
    [Serializable]
    public class UploadVoiceResponse
    {
        public string taskId;
        public string audioUrl;
    }

    [Serializable]
    public class TaskStatusResponse
    {
        public const string StatusCompleted = "completed";
        public const string StatusFailed = "failed";

        public string status;
        public string message;
        public int score;
        public string recognizedSentence;
        // 구버전 서버는 대문자 키(RecognizedSentence)로 응답하므로 호환용으로 함께 받습니다. (JsonUtility는 대소문자 구분)
        public string RecognizedSentence;

        public bool IsCompleted => status == StatusCompleted;
        public bool IsFailed => status == StatusFailed;
        public string Sentence => !string.IsNullOrEmpty(recognizedSentence) ? recognizedSentence : (RecognizedSentence ?? string.Empty);

        public static TaskStatusResponse Failed(string reason) => new TaskStatusResponse { status = StatusFailed, message = reason };
    }

    [System.Serializable]
    public class DefaultPitchResponse
    {
        public string userId;
        public float defaultPitch;
    }

    public class WebServerModel
    {
        private static WebServerModel instance;
        public static WebServerModel Instance => instance ??= new WebServerModel();

        public string baseUrl => ServerConfig.BaseUrl;

        private static string AuthHeader => "Bearer " + Managers.LocalDataManagers.LocalDataManager.Instance?.userToken;

        private WebServerModel() 
        {
            Debug.Log("[WebServerModel] 순수 C# 웹 서버 통신 모델이 메모리에 로드되었습니다.");
        }

        // ==========================================
        // 🎙️ 1. 음성 바이너리 & 메타데이터 업로드
        // ==========================================
        public async Task<UploadVoiceResponse> UploadVoiceAsync(byte[] wavBytes, string userId, string concept, string prefix, List<string> wordNames)
        {
            try
            {
                VoiceMetadata metadata = new VoiceMetadata
                {
                    userId = userId,
                    concept = concept,
                    prefix = prefix,
                    wordNames = wordNames
                };
                string metadataJson = JsonUtility.ToJson(metadata);

                WWWForm form = new WWWForm();
                form.AddField("metadata", metadataJson);
                form.AddBinaryData("audio", wavBytes, "voice.wav", "audio/wav"); 

                using (UnityWebRequest www = UnityWebRequest.Post($"{baseUrl}/upload-voice-async", form))
                {
                    www.SetRequestHeader("Authorization", AuthHeader);
                    var operation = www.SendWebRequest();
                    while (!operation.isDone) await Task.Yield();
                    
                    if (www.result == UnityWebRequest.Result.Success)
                    {
                        return JsonUtility.FromJson<UploadVoiceResponse>(www.downloadHandler.text);
                    }

                    Debug.LogWarning($"[WebServerModel] 음성 업로드 통신 실패: {www.error}");
                    return null;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[WebServerModel] 업로드 중 예외 발생: {e.Message}");
                return null;
            }
        }

        // ==========================================
        // ⏳ 2. 채점 결과 조회
        // 반환값: null = 아직 채점 중 / IsCompleted = 완료 / IsFailed = 채점 실패 또는 통신 실패
        // (통신 실패를 만점으로 위장하지 않습니다)
        // ==========================================
        public async Task<TaskStatusResponse> GetEvaluationResultAsync(string taskId)
        {
            if (string.IsNullOrEmpty(taskId))
            {
                return TaskStatusResponse.Failed("taskId가 비어 있습니다.");
            }

            try
            {
                using (UnityWebRequest www = UnityWebRequest.Get($"{baseUrl}/evaluation-result?taskId={UnityWebRequest.EscapeURL(taskId)}"))
                {
                    var operation = www.SendWebRequest();
                    while (!operation.isDone) await Task.Yield();

                    string body = www.downloadHandler?.text;
                    TaskStatusResponse responseData = null;
                    if (!string.IsNullOrEmpty(body))
                    {
                        try { responseData = JsonUtility.FromJson<TaskStatusResponse>(body); }
                        catch (Exception) { responseData = null; }
                    }

                    if (www.result == UnityWebRequest.Result.Success)
                    {
                        if (responseData == null) return TaskStatusResponse.Failed("응답 파싱 실패");
                        if (responseData.IsCompleted || responseData.IsFailed) return responseData;
                        return null; // processing
                    }

                    // 서버가 채점 실패를 HTTP 500 + status=failed 로 알려주는 경우
                    if (responseData != null && responseData.IsFailed) return responseData;

                    Debug.LogWarning($"[WebServerModel] 평가 결과 조회 실패: {www.error}");
                    return TaskStatusResponse.Failed(www.error);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[WebServerModel] 평가 결과 조회 중 예외: {e.Message}");
                return TaskStatusResponse.Failed(e.Message);
            }
        }

        // 결과가 완료/실패로 확정될 때까지 폴링합니다. 시간 초과 시 Failed를 반환합니다.
        public async Task<TaskStatusResponse> PollEvaluationResultAsync(string taskId, int maxAttempts, int intervalMs = 1000)
        {
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                TaskStatusResponse result = await GetEvaluationResultAsync(taskId);
                if (result != null) return result;
                await Task.Delay(intervalMs);
            }
            return TaskStatusResponse.Failed("채점 시간 초과");
        }

        // ==========================================
        // 🎚️ 3. 초기 보이스 세팅 (디폴트 피치) 저장
        // ==========================================
        public async Task<bool> SetDefaultPitchAsync(string userId, float defaultPitch)
        {
            try
            {
                string jsonBody = $"{{\"userId\": \"{userId}\", \"defaultPitch\": {defaultPitch}}}";
                
                using (UnityWebRequest www = new UnityWebRequest($"{baseUrl}/default-pitch", "PUT"))
                {
                    byte[] bodyRaw = System.Text.Encoding.UTF8.GetBytes(jsonBody);
                    www.uploadHandler = new UploadHandlerRaw(bodyRaw);
                    www.downloadHandler = new DownloadHandlerBuffer();
                    www.SetRequestHeader("Content-Type", "application/json");
                    www.SetRequestHeader("Authorization", AuthHeader);

                    var operation = www.SendWebRequest();
                    while (!operation.isDone) await Task.Yield();

                    if (www.result == UnityWebRequest.Result.Success)
                    {
                        Debug.Log("디폴트 피치 입력 성공~");
                        return true;
                    }

                    Debug.LogWarning($"[WebServerModel] 디폴트 피치 저장 실패: {www.error}");
                    return false;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[WebServerModel] 피치 저장 예외: {e.Message}");
                return false;
            }
        }

        // ==========================================
        // 🎚️ 4. 초기 보이스 세팅 (디폴트 피치) 조회
        // ==========================================
        public async Task<float> GetDefaultPitchAsync(string userId)
        {
            try
            {
                string url = $"{baseUrl}/default-pitch?userId={userId}";

                using (UnityWebRequest www = UnityWebRequest.Get(url))
                {
                    var operation = www.SendWebRequest();
                    while (!operation.isDone) await Task.Yield();

                    if (www.result == UnityWebRequest.Result.Success)
                    {
                        DefaultPitchResponse response = JsonUtility.FromJson<DefaultPitchResponse>(www.downloadHandler.text);
                        Debug.Log("디폴트 피치 조회 성공");
                        return response.defaultPitch;
                    }
                    else
                    {
                        Debug.LogWarning($"[WebServerModel] 피치 조회 실패 (무시됨, 기본값 반환): {www.error}");
                        return 0f; // 실패 시 게임이 터지지 않도록 기본 피치값(0) 반환
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[WebServerModel] 피치 조회 중 예외 (무시됨, 기본값 반환): {e.Message}");
                return 0f; 
            }
        }
    }
}