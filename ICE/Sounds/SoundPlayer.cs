using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace ICE.Sounds
{
    public static class SoundPlayer
    {
        private static int failureLogged;

        // 呼叫端多在主執行緒（停止收尾、設定頁試聽）：MP3 解析、WaveOutEvent.Init 與第一次 JIT 一律丟到執行緒池。
        public static Task PlaySoundAsync()
        {
            var volume = C.SoundVolume;
            return Task.Run(() => PlayCoreAsync(volume));
        }

        private static async Task PlayCoreAsync(float volume)
        {
            try
            {
                string sound = "ICE.Sounds.Task_Completed.mp3";
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(sound);

                if (stream == null)
                {
                    PluginLog.Warning($"Could not find embedded resource: {sound}");
                    return;
                }

                using var memoryStream = new MemoryStream();
                await stream.CopyToAsync(memoryStream).ConfigureAwait(false);
                memoryStream.Position = 0;

                using var reader = new Mp3FileReader(memoryStream);

                var sampleProvider = reader.ToSampleProvider();
                var volumeProvider = new VolumeSampleProvider(sampleProvider)
                {
                    Volume = volume // Apply volume at sample level (0.0 to 1.0)
                };

                var waveOut = new WaveOutEvent();
                waveOut.Volume = 1.0f;

                var tcs = new TaskCompletionSource<bool>();

                waveOut.PlaybackStopped += (sender, args) =>
                {
                    tcs.TrySetResult(true);
                    waveOut.Dispose(); // Dispose after playback stops
                };

                waveOut.Init(volumeProvider.ToWaveProvider16());
                waveOut.Play();

                await tcs.Task.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // 跑在執行緒池上：例外不可逃出去；同一次載入只記第一次，之後的失敗多半同因。
                if (Interlocked.Exchange(ref failureLogged, 1) == 0)
                    PluginLog.Error($"Failed to play sound (later failures in this session are not logged): {ex}");
            }
        }
    }
}