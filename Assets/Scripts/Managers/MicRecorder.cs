using System;
using UnityEngine;
using SpellBattle.Core.Audio;

namespace Managers.VoiceManagers
{
    public class MicRecorder : MonoBehaviour
    {
        private const int MaxRecordSeconds = 10;
        private const int SampleRate = 44100;
        private const float NoiseGateThreshold = 0.02f;

        public AudioClip recordingClip;
        public string currentDeviceName { get; private set; }

        // 🎙️ 1. 녹음 시작
        public void StartRecord(int deviceIndex)
        {
            if (Microphone.devices.Length == 0)
            {
                Debug.LogWarning("[MicRecorder] 사용 가능한 마이크가 없습니다.");
                recordingClip = null;
                currentDeviceName = null;
                return;
            }

            // 저장된 장치 인덱스가 현재 장치 목록 범위를 벗어나면 기본 장치(0)로 대체
            if (deviceIndex < 0 || deviceIndex >= Microphone.devices.Length) deviceIndex = 0;
            currentDeviceName = Microphone.devices[deviceIndex];
            
            recordingClip = Microphone.Start(currentDeviceName, false, MaxRecordSeconds, SampleRate);
            Debug.Log($"[MicRecorder] 녹음 시작: {currentDeviceName}");
        }

        // 🛑 2. 녹음 종료 및 WAV 바이트 배열 반환 (실제로 녹음된 구간만, 잡음 제거 후)
        public byte[] StopAndGetWav()
        {
            if (recordingClip == null)
            {
                Debug.LogWarning("[MicRecorder] 녹음된 클립이 없습니다.");
                return Array.Empty<byte>();
            }

            // 녹음을 멈추기 전에 실제로 녹음된 위치를 기록 (최대 길이 전체가 아닌 말한 구간까지만 전송)
            int recordedFrames = Microphone.IsRecording(currentDeviceName)
                ? Microphone.GetPosition(currentDeviceName)
                : recordingClip.samples;
            Microphone.End(currentDeviceName);
            if (recordedFrames <= 0) recordedFrames = recordingClip.samples;

            float[] samples = new float[recordingClip.samples * recordingClip.channels];
            recordingClip.GetData(samples, 0);

            int sampleCount = recordedFrames * recordingClip.channels;
            AudioAnalysis.ApplyNoiseGate(samples, sampleCount, NoiseGateThreshold);
            recordingClip.SetData(samples, 0);

            Debug.Log("[MicRecorder] 녹음 종료. 잡음 제거 후 WAV로 변환합니다.");
            return WavUtility.EncodePcm16(samples, sampleCount, recordingClip.channels, recordingClip.frequency);
        }
    }
}
