using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Services.Ui;

namespace MediaEngine.Web.Components.Rules;

public static class ViewRuleCatalog
{
    public static RuleBuilderCatalog Instance { get; } = new()
    {
        Domain = "view",
        Eyebrow = "Smart Gallery membership",
        Title = "Build rules",
        Description = "Choose which personal-media items belong in this Smart Gallery.",
        DefaultCategory = "media",
        ShowSortControls = true,
        Capabilities = new(PeopleMetadata: true, PlaceMetadata: true, FaceRecognition: false, SemanticSearch: false, Ocr: false),
        Categories =
        [
            new("media", "Media", AppMaterialIcons.Outlined.PhotoLibrary),
            new("discovery", "People & places", AppMaterialIcons.Outlined.People),
            new("capture", "Capture", AppMaterialIcons.Outlined.PhotoCamera),
            new("library", "My library", AppMaterialIcons.Outlined.Inventory2),
            new("documents", "Documents", AppMaterialIcons.Outlined.Description),
        ],
        SortFields =
        [
            new("captured_date", "Capture date"), new("added_at", "Date added"), new("file_name", "File name"),
            new("duration", "Duration"), new("media_type", "Media type"),
        ],
        Fields =
        [
            Choice("media", "media_type", "Media type", AppMaterialIcons.Outlined.PhotoLibrary, [new("image", "Photos"), new("video", "Videos"), new("audio", "Audio"), new("document", "Documents")]),
            Lookup("media", "file_type", "File type", AppMaterialIcons.Outlined.InsertDriveFile, "view.file-types"),
            Choice("media", "rating", "Rating", AppMaterialIcons.Outlined.Star,
                [new("0", "Unrated"), new("1", "1 star"), new("2", "2 stars"), new("3", "3 stars"), new("4", "4 stars"), new("5", "5 stars")]),
            Choice("media", "dynamic_range", "Dynamic range", AppMaterialIcons.Outlined.PhotoLibrary, [new("hdr", "HDR"), new("sdr", "SDR"), new("unknown", "Unknown")]),
            Choice("media", "orientation", "Orientation", AppMaterialIcons.Outlined.CropRotate, [new("landscape", "Landscape"), new("portrait", "Portrait"), new("square", "Square")]),
            Text("media", "duration", "Duration", AppMaterialIcons.Outlined.Schedule, RuleOperators.Number),
            Text("capture", "captured_date", "Capture date", AppMaterialIcons.Outlined.CalendarToday,
                [new("eq", "is on"), new("gt", "is after"), new("lt", "is before"), new("between", "is between")]),
            Text("media", "timeline_search", "Photo search", AppMaterialIcons.Outlined.Search, [RuleOperators.Contains]),
            new("capture", "timeline_date", "Timeline date", "Use date added when capture date is unknown.", AppMaterialIcons.Outlined.CalendarToday,
                [new("eq", "is on"), new("gt", "is after"), new("lt", "is before"), new("gte", "on or after"), new("lte", "on or before"), new("between", "is between")],
                new(RuleValueProviderKind.Date)),
            Text("discovery", "map_search", "Place, region or country", AppMaterialIcons.Outlined.Search, [RuleOperators.Contains]),
            Text("discovery", "map_area", "Map area (lat, lon, km or S, W, N, E)", AppMaterialIcons.Outlined.Place, [RuleOperators.Is]),
            Text("discovery", "map_spot", "Map hotspot", AppMaterialIcons.Outlined.Place, [RuleOperators.Is]),
            Lookup("discovery", "people", "People", AppMaterialIcons.Outlined.People, "view.people", "people-metadata"),
            Lookup("discovery", "place", "Place", AppMaterialIcons.Outlined.Place, "view.places", "place-metadata"),
            Lookup("library", "device", "Device", AppMaterialIcons.Outlined.Devices, "view.devices"),
            new("library", "tags", "Tags", "Filter by tags metadata.", AppMaterialIcons.Outlined.LocalOffer,
                [RuleOperators.Is, RuleOperators.IsAny, new("all", "has all of"), RuleOperators.IsNot, RuleOperators.Known, RuleOperators.Unknown],
                new(RuleValueProviderKind.DeferredLookup, "view.tags", SearchPlaceholder: "Search tags…")),
            Boolean("library", "favorite", "Favorite", AppMaterialIcons.Outlined.FavoriteBorder),
            Lookup("library", "owner", "Owner", AppMaterialIcons.Outlined.PersonOutline, "view.owners"),
            Lookup("library", "source", "Source", AppMaterialIcons.Outlined.FolderOpen, "view.sources"),
            Lookup("documents", "correspondent", "Correspondent", AppMaterialIcons.Outlined.PersonOutline, "view.correspondents"),
            Lookup("documents", "document_type", "Document type", AppMaterialIcons.Outlined.Description, "view.document-types"),
            Text("documents", "document_date", "Document date", AppMaterialIcons.Outlined.CalendarToday,
                [new("eq", "is on"), new("gt", "is after"), new("lt", "is before"), new("between", "is between"), new("within", "is within the range"), RuleOperators.Known, RuleOperators.Unknown]),
            Choice("documents", "filing_state", "Filing state", AppMaterialIcons.Outlined.Inbox, [new("inbox", "In the Inbox"), new("filed", "Filed")]),
            Text("documents", "text_contains", "Words in the document", AppMaterialIcons.Outlined.Search, [RuleOperators.Contains]),
        ],
    };

    internal static RuleFieldDefinition Choice(string category, string key, string label, string icon, IReadOnlyList<RuleOptionDefinition> options) =>
        new(category, key, label, $"Filter by {label.ToLowerInvariant()}.", icon, [RuleOperators.Is, RuleOperators.IsNot],
            new(RuleValueProviderKind.StaticOptions, $"view.{key}", options));

    internal static RuleFieldDefinition Text(string category, string key, string label, string icon, IReadOnlyList<RuleOperatorDefinition> operators) =>
        new(category, key, label, $"Filter by {label.ToLowerInvariant()}.", icon, operators, new(RuleValueProviderKind.Text));

    private static RuleFieldDefinition Lookup(string category, string key, string label, string icon, string providerKey, string? requiredCapability = null) =>
        new(category, key, label, $"Filter by {label.ToLowerInvariant()} metadata.", icon, RuleOperators.Lookup,
            new(RuleValueProviderKind.DeferredLookup, providerKey, SearchPlaceholder: $"Search {label.ToLowerInvariant()}…"), requiredCapability);

    internal static RuleFieldDefinition Boolean(string category, string key, string label, string icon) =>
        new(category, key, label, $"Include items based on {label.ToLowerInvariant()} state.", icon, RuleOperators.Boolean, new(RuleValueProviderKind.Boolean));
}
