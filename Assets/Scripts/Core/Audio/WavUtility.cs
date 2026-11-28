using System;
using System.IO;
using System.Text;

namespace SpellBattle.Core.Audio
{
    // 16bit PCM WAV 인코딩/디코딩 (UnityEngine.AudioClip에 의존하지 않는 순수 로직)
    public static class WavUtility
    {
        public const int HeaderSize = 44;

        public static byte[] EncodePcm16(float[] samples, int sampleCount, int channels, int frequency)
        {
            if (samples == null) throw new ArgumentNullException(nameof(samples));
            sampleCount = Math.Max(0, Math.Min(sampleCount, samples.Length));

            using (var stream = new MemoryStream(HeaderSize + sampleCount * 2))
            using (var writer = new BinaryWriter(stream))
            {
                const ushort bitsPerSample = 16;
                uint dataSize = (uint)(sampleCount * (bitsPerSample / 8));

                writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(36 + dataSize);
                writer.Write(Encoding.ASCII.GetBytes("WAVE"));
                writer.Write(Encoding.ASCII.GetBytes("fmt "));
                writer.Write(16u);                  // Subchunk1Size (PCM)
                writer.Write((ushort)1);            // AudioFormat (PCM)
                writer.Write((ushort)channels);
                writer.Write((uint)frequency);
                writer.Write((uint)(frequency * channels * (bitsPerSample / 8)));
                writer.Write((ushort)(channels * (bitsPerSample / 8)));
                writer.Write(bitsPerSample);
                writer.Write(Encoding.ASCII.GetBytes("data"));
                writer.Write(dataSize);

                for (int i = 0; i < sampleCount; i++)
                {
                    float clamped = Math.Max(-1f, Math.Min(1f, samples[i]));
                    writer.Write((short)(clamped * 32767f));
                }

                return stream.ToArray();
            }
        }

        /// <summary>
        /// 44바이트 표준 헤더의 16bit PCM WAV를 float 샘플(-1~1)로 변환합니다.
        /// </summary>
        public static bool TryDecodePcm16(byte[] wav, out float[] samples, out int channels, out int frequency)
        {
            samples = null;
            channels = 0;
            frequency = 0;
            if (wav == null || wav.Length <= HeaderSize) return false;

            channels = BitConverter.ToInt16(wav, 22);
            frequency = BitConverter.ToInt32(wav, 24);
            int dataSize = BitConverter.ToInt32(wav, 40);
            if (channels <= 0 || frequency <= 0) return false;

            int available = Math.Min(dataSize, wav.Length - HeaderSize) / 2;
            samples = new float[available];
            for (int i = 0; i < available; i++)
            {
                samples[i] = BitConverter.ToInt16(wav, HeaderSize + i * 2) / 32768f;
            }
            return true;
        }
    }

    public static class AudioAnalysis
    {
        public static bool IsSilent(float[] samples, float threshold)
        {
            if (samples == null) return true;
            foreach (float s in samples)
            {
                if (Math.Abs(s) > threshold) return false;
            }
            return true;
        }

        /// <summary>임계값보다 큰 소리가 마지막으로 나온 샘플 인덱스. 없으면 -1.</summary>
        public static int LastAudibleSampleIndex(float[] samples, float threshold)
        {
            if (samples == null) return -1;
            for (int i = samples.Length - 1; i >= 0; i--)
            {
                if (Math.Abs(samples[i]) > threshold) return i;
            }
            return -1;
        }

        /// <summary>임계값 미만의 작은 소리를 0으로 만들어 배경 잡음을 제거합니다.</summary>
        public static void ApplyNoiseGate(float[] samples, int count, float threshold)
        {
            if (samples == null) return;
            count = Math.Min(count, samples.Length);
            for (int i = 0; i < count; i++)
            {
                if (Math.Abs(samples[i]) < threshold) samples[i] = 0f;
            }
        }
    }
}
