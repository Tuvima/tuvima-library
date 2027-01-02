using MediaEngine.AI.Speech;
using MediaEngine.AI.Whisper;

namespace MediaEngine.AI.Tests;

public sealed class SpeechDecoderTests
{
    [Fact]
    public void TokensAreJoinedAndBoundedWithoutLosingPunctuation()
    {
        var words = NarrationDecoder.Words(["▁Chap", "ter", " one", "."], [0, .1f, .4f, .7f], 1000);
        Assert.Equal(["Chapter", "one."], words.Select(s => s.Text));
        Assert.Equal(400, words[0].EndMs);
        Assert.Equal(1000, words[^1].EndMs);
    }

    [Fact]
    public void EmptySpeechOutputRetriesAtDifferentPausesWithoutDuplicatingPartialResults()
    {
        var count = 0;
        var audio = Enumerable.Repeat(.1f, 16000 * 12).ToArray();
        var result = NarrationDecoder.Run(audio, true, clip =>
        {
            count++;
            if (count <= 6)
            {
                return [];
            }
            return Enumerable.Range(0, clip.Length / 8000)
                .Select(i => new TranscriptionSegment { StartMs = i * 500, EndMs = i * 500 + 400, Text = "speech" }).ToList();
        }, default);
        Assert.Equal(9, count);
        Assert.NotEmpty(result);
        Assert.True(result.Zip(result.Skip(1)).All(p => p.First.EndMs <= p.Second.StartMs));
        Assert.InRange(result[^1].EndMs, 11000, 12000);
    }

    [Fact]
    public void SilenceDoesNotCauseRepeatedInference()
    {
        var count = 0;
        Assert.Empty(NarrationDecoder.Run(new float[16000 * 12], true, _ => { count++; return []; }, default));
        Assert.Equal(2, count);
    }

    [Fact]
    public void HeadingDoesNotAbsorbThePauseBeforeNarration()
    {
        float[] audio = new float[16000 * 2];
        Array.Fill(audio, .1f, 0, 16000);
        var words = NarrationDecoder.Words([" Chapter", " two", " Once"], [0, .5f, 1.8f], 2000);
        NarrationDecoder.TrimPauses(audio, words);
        Assert.InRange(words[1].EndMs, 990, 1010);
    }

    [Fact]
    public void CancellationStopsBeforeTheNextChunk()
    {
        using var stop = new CancellationTokenSource();
        var count = 0;
        Assert.Throws<OperationCanceledException>(() =>
            NarrationDecoder.Run(new float[16000 * 15], false, _ =>
            {
                count++;
                stop.Cancel();
                return [];
            }, stop.Token));
        Assert.Equal(1, count);
    }
}
