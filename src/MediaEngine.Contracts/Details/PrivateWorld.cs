using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.Details;

public sealed record PrivateWorld(string Version, Guid? Guide, WorldLink[] Links, Guid? Receipt = null, string? Error = null,
    WorldSource[]? Sources = null, WorldRule[]? Rules = null, WorldJoin[]? Joins = null);
public sealed record WorldSource(Guid Asset, string Label, bool Visible, string? CopyKey = null, Guid? Work = null);
public sealed record WorldRule(string Relation, string Label, string[] Subjects, string[] Targets);
public sealed record WorldJoin(Guid Id, Guid Alias, string Name, Guid Into, string Target, string Reason, string Accepted);
public sealed record WorldLink(Guid Id, Guid From, string Name, string Label, Guid To, string Target,
    string Type, string Reference, string Accepted, bool Forward = true, string Relation = "Crew", string? Role = null,
    int? Reveal = null, string? Picture = null, string? Origin = null, WorldArticle? Article = null, PortableWorldPlacement? Placement = null);
public sealed record WorldArticle(Guid Id, string Introduction, string Aliases, string Reference, int? Reveal, string Accepted);
public sealed record CrewEdit(string Version, Guid Operation, Guid? Undo = null,
    Guid? Character = null, string? Name = null, Guid? Craft = null, string? Vessel = null,
    string? Type = null, string? Role = null, string? Reference = null,
    bool Confirmed = false, bool Introduction = false, int? Reveal = null,
    string Subject = "individual", string Relation = "Crew", string? Illustration = null, Guid? Replace = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PortableWorldFact(string Name, string Subject, string Relation, string? Role, string Target,
    string Type, string Reference, int? Reveal, PortableWorldPlacement? Placement = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PortableWorldPlacement(string Kind, double Position, string? Locator = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldFileExchange(int Format, PortableWorldFact[] Facts, string? CopyKey = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldTransfer(string Version, Guid? Recipient = null, Guid[]? Selection = null,
    string? Revision = null, WorldFileExchange? Import = null, WorldEventEdit? Event = null, WorldArticleEdit? Article = null);
public sealed record WorldArticleEdit(Guid Entry, string Introduction, string Aliases, string Reference, bool SafeFromStart, int? Reveal, Guid? Replace = null);
public sealed record WorldEventEdit(Guid Bookmark, string Name, Guid Place, Guid[] Participants, string Reference, int Reveal);
public sealed record LensSource(string Kind, int? Number = null, bool ByWork = false);
public sealed record LensPosition(string Kind, int? Number = null, string? Device = null, DateTimeOffset? Recorded = null,
    double? Seconds = null, double? Percent = null);
public sealed record BeaconRequest(Guid Profile, string Device, Guid? Reveal = null, bool Recall = false, string? Selection = null,
    LensSource? Source = null);
public sealed record LensRequest(Guid Profile, double? Percent = null, Guid? Reveal = null, double? Seconds = null, int? Page = null, string? Locator = null, string? FollowDevice = null,
    bool Recall = false, string? Selection = null, bool IncludePassages = false, LensSource? Source = null);
public sealed record LensView(string Source, string Mode, WorldLink[] Links, Guid[] Hidden, WorldLink? Detail, LensMark[]? Marks = null, Guid Work = default, string[]? Cast = null,
    PersonalGuide[]? Guides = null, Guid? InitialGuide = null, LensMemory? Memory = null, bool OfferRecap = false,
    LensPosition? Position = null, string? Media = null, LensScene? Scene = null);

public sealed record PersonalGuide(Guid Collection, string Name, Guid Source, Guid Target, string Title, string Note);
public sealed record GuideChoice(Guid Source, Guid Target, string Note, bool Current = true);
public sealed record GuideSettings(bool Enabled, GuideChoice[] Choices);
public sealed record GuideUpdate(bool Enabled, GuideChoice? Change = null);
public sealed record LensMark(string Category, string Label, Guid? Personal);
public sealed record LensCopy(Guid Profile, Guid Bookmark, Guid Recipient, string Category, string Label, bool Remove = false);
