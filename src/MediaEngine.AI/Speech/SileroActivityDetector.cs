using MediaEngine.AI.Configuration;
using MediaEngine.AI.Infrastructure;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using SherpaOnnx;

namespace MediaEngine.AI.Speech;

public sealed record SpeechRange(long StartMs, long EndMs);

public interface ISpeechActivityDetector
{
    bool IsAvailable { get; }
    Task<IReadOnlyList<SpeechRange>> DetectAsync(string mono16kWavPath, CancellationToken ct);
}

public sealed class SileroActivityDetector(
    AiSettings settings, ModelInventory inventory, SharedAiRuntime runtime, IModelLifecycleManager lifecycle)
    : ISpeechActivityDetector
{
    private const AiModelRole Role = AiModelRole.SpeechActivity;

    public bool IsAvailable => settings.AudioPackEnabled &&
        inventory.GetState(Role) is AiModelState.Ready or AiModelState.Loaded;

    public async Task<IReadOnlyList<SpeechRange>> DetectAsync(string mono16kWavPath, CancellationToken ct)
    {
        if (!IsAvailable)
        {
            return [];
        }
        await using var lease = await ((IModelRuntimeCoordinator)lifecycle).AcquireInferenceLeaseAsync(Role, ct).ConfigureAwait(false);
        runtime.EnsureSpeech();
        var audio = SpeechFiles.ReadPcm(mono16kWavPath);
        var config = new VadModelConfig();
        config.SileroVad.Model = inventory.GetModelPath(Role);
        config.SileroVad.WindowSize = 512;
        config.SileroVad.Threshold = .5f;
        config.SileroVad.MinSilenceDuration = .2f;
        config.SileroVad.MinSpeechDuration = .15f;
        config.SileroVad.MaxSpeechDuration = 20;
        config.NumThreads = 1;
        config.SampleRate = 16000;
        using var vad = new VoiceActivityDetector(config, 60);
        var intervals = new List<SpeechRange>();
        for (var i = 0; i < audio.Length; i += 512)
        {
            ct.ThrowIfCancellationRequested();
            vad.AcceptWaveform(audio[i..Math.Min(audio.Length, i + 512)]);
            Drain();
        }
        vad.Flush();
        Drain();
        return intervals;

        void Drain()
        {
            while (!vad.IsEmpty())
            {
                var segment = vad.Front();
                var end = Math.Min(audio.Length, segment.Start + segment.Samples.Length);
                if (end > segment.Start && segment.Start >= 0)
                {
                    intervals.Add(new(segment.Start / 16, end / 16));
                }
                vad.Pop();
            }
        }
    }
}
