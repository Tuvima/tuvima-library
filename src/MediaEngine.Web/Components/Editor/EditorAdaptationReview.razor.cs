using MediaEngine.Contracts.Playback;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace MediaEngine.Web.Components.Editor;

public partial class EditorAdaptationReview
{
    [Parameter, EditorRequired] public Guid Screen { get; set; }
    [Parameter] public bool Phone { get; set; }

    private Guid? _profile;
    private bool _open, _speech, _localAi, _busy, _saving, _stale;
    private string _query = "", _term = "";
    private string? _notice;
    private AdaptationBook[] _books = [];
    private AdaptationBook? _book;
    private AdaptationResult? _result;
    private PassagePreview? _preview;
    private CancellationTokenSource? _operation;
    private int _index;
    private AlignmentDecision? _confirmAbsence;
    private AdaptationCandidate? Current => _result?.Candidates.ElementAtOrDefault(_index);
    private bool Adjusted => _preview != null && _preview.Position != Current?.Book;
    private ElementReference _video;
    private string Assessment(SceneAssessment assessment) => T(assessment switch
    {
        SceneAssessment.LikelyEvent => "Adaptation_Likely",
        SceneAssessment.PossibleReference => "Adaptation_Reference",
        SceneAssessment.RepeatedPassage => "Adaptation_Repeated",
        SceneAssessment.WeakEvidence => "Adaptation_Weak",
        _ => "Adaptation_Check"
    });

    private Task PlayScene() => Run(async ct =>
    {
        var result = _result!;
        var pair = new AdaptationRequest(_profile!.Value, result.BookAssetId, result.SubtitleTrackId, result.UsedSpeech, _localAi);
        var clip = await Api.PreviewSceneAsync(Screen, new(pair, result.Revision, _index), ct);
        ct.ThrowIfCancellationRequested();
        if (clip == null)
        {
            _notice = L["Adaptation_ClipFailed"].Value;
            return;
        }
        try
        {
            await using var module = await JS.InvokeAsync<IJSObjectReference>("import", ct, "./js/scene-review.js");
            using var stream = new DotNetStreamReference(new MemoryStream(clip, writable: false));
            await module.InvokeVoidAsync("play", ct, _video, stream);
        }
        catch (JSException) when (!ct.IsCancellationRequested)
        {
            _notice = L["Adaptation_ClipFailed"].Value;
        }
    });

    private string T(string key) => L[key].Value;
    private string Status(AlignmentDecision decision) => T(decision switch
    {
        AlignmentDecision.PassageOmitted => "Versions_OmittedTitle",
        AlignmentDecision.ScreenOnly => "Versions_OnlyTitle",
        AlignmentDecision.Keep => "Adaptation_Kept",
        AlignmentDecision.Reject => "Adaptation_Rejected",
        AlignmentDecision.RelatedOnly => "Adaptation_RelatedOnly",
        _ => "Adaptation_Pending"
    });

    private string DecisionLabel(AlignmentDecision decision) => T(decision switch
    {
        AlignmentDecision.RelatedOnly => "Adaptation_RelatedOnly",
        AlignmentDecision.Reject => "Adaptation_Reject",
        _ => "Adaptation_Reset"
    });

    private string Evidence(AdaptationCandidate candidate) => candidate.Evidence switch
    {
        AlignmentEvidence.Phrase => L["Adaptation_Phrase", candidate.PhraseLength].Value,
        AlignmentEvidence.Corroborated => T("Adaptation_Corroborated"),
        _ => T("Adaptation_Similarity")
    };

    private static string Stamp(long ms) => TimeSpan.FromMilliseconds(ms).ToString(@"hh\:mm\:ss");

    private string Caption(AdaptationBook option)
    {
        var edition = _books.Count(b => b.Title == option.Title) > 1
            ? L["Adaptation_Edition", Array.IndexOf(_books, option) + 1].Value : null;
        return string.Join(" · ", new[] { option.Author, option.Year, edition }.Where(s => !string.IsNullOrWhiteSpace(s)));
    }

    protected override void OnInitialized()
    {
        _profile = Session.ActiveProfileId;
        Session.OnAuthorityChanged += AuthorityChanged;
    }

    private void AuthorityChanged() => _ = InvokeAsync(() =>
    {
        Cancel();
        _profile = Session.ActiveProfileId;
        Clear();
        _books = [];
        _query = "";
        _open = _speech = _localAi = false;
        StateHasChanged();
    });

    private void Clear()
    {
        _confirmAbsence = null;
        _book = null;
        _result = null;
        _preview = null;
        _notice = null;
        _term = "";
        _index = 0;
        _stale = false;
    }

    private void Toggle()
    {
        Clear();
        _open = !_open;
    }

    private void Cancel()
    {
        _operation?.Cancel();
        _operation = null;
        _busy = _saving = false;
    }

    private async Task Run(Func<CancellationToken, Task> action, bool saving = false)
    {
        if (_busy || _profile == null || Session.ActiveProfileId != _profile)
        {
            return;
        }
        _confirmAbsence = null;
        using var source = new CancellationTokenSource();
        _operation = source;
        _busy = true;
        _saving = saving;
        _notice = null;
        try
        {
            await action(source.Token);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            if (!source.IsCancellationRequested)
            {
                _notice = L["Adaptation_Failed"].Value;
            }
        }
        finally
        {
            if (_operation == source)
            {
                _operation = null;
                _busy = _saving = false;
            }
        }
    }

    private Task Find() => Run(async ct =>
    {
        _books = [];
        var books = await Api.FindAdaptationBooksAsync(Screen, new(_profile!.Value, _query.Trim()), ct);
        ct.ThrowIfCancellationRequested();
        _books = books ?? [];
        _notice = books == null ? L["Adaptation_BookError"].Value : books.Length == 0 ? L["Adaptation_NoBooks"].Value : null;
    });

    private Task Choose(AdaptationBook book)
    {
        Clear();
        _book = book;
        return Load();
    }

    private Task Load() => Run(async ct =>
    {
        _result = null;
        _preview = null;
        var result = await Api.CompareAdaptationAsync(Screen, new(_profile!.Value, _book!.AssetId, UseSpeech: _speech, UseLocalAi: _localAi), ct);
        ct.ThrowIfCancellationRequested();
        _result = result;
        _stale = false;
        _term = "";
        if (result == null || result.Candidates.Length == 0)
        {
            _notice = result == null ? (_localAi ? L["Adaptation_NoAi"].Value : _speech ? L["Adaptation_NoSpeech"].Value : L["Adaptation_NoData"].Value) : L["Adaptation_NoMatches"].Value;
            return;
        }
        _index = Math.Min(_index, result.Candidates.Length - 1);
        await Preview(ct);
    });

    private Task Move(int offset) => Run(async ct =>
    {
        _index += offset;
        _preview = null;
        _term = "";
        await Preview(ct);
    });

    private Task Browse(EditionPosition? position, string? term = null) => Run(ct => Preview(ct, position, term));

    private async Task Preview(CancellationToken ct, EditionPosition? position = null, string? term = null)
    {
        var result = _result!;
        var pair = new AdaptationRequest(_profile!.Value, result.BookAssetId, result.SubtitleTrackId, result.UsedSpeech, _localAi);
        var preview = await Api.PreviewAdaptationAsync(Screen, new(pair, result.Revision, _index, position, term), ct);
        ct.ThrowIfCancellationRequested();
        if (preview == null)
        {
            _notice = term == null ? L["Adaptation_Missing"].Value : L["Adaptation_NotFound"].Value;
            return;
        }
        _preview = preview;
    }

    private Task Decide(AlignmentDecision decision) => Run(async ct =>
    {
        var result = _result!;
        var edit = new AdaptationReview(_profile!.Value, result.BookAssetId, result.Revision, _index, decision,
            result.Version, Adjusted ? _preview!.Position : null, result.SubtitleTrackId, result.UsedSpeech, _localAi);
        var success = await Api.ReviewAdaptationAsync(Screen, edit, ct);
        ct.ThrowIfCancellationRequested();
        if (!success)
        {
            _notice = L["Adaptation_Changed"].Value;
            _stale = true;
            return;
        }

        var updated = await Api.CompareAdaptationAsync(Screen,
            new(_profile.Value, result.BookAssetId, result.SubtitleTrackId, result.UsedSpeech, _localAi), ct);
        ct.ThrowIfCancellationRequested();
        if (updated == null || updated.Revision != result.Revision || updated.Version != result.Version + 1)
        {
            _notice = L["Adaptation_Changed"].Value;
            _stale = true;
            return;
        }
        _result = updated;
        _notice = L["Adaptation_Saved"].Value;
        if (_preview?.Position != Current?.Book)
        {
            _preview = null;
            await Preview(ct);
        }
    }, saving: true);

    public void Dispose()
    {
        Session.OnAuthorityChanged -= AuthorityChanged;
        Cancel();
    }
}
