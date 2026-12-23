namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal enum PictureKind { Depiction, Illustration, Performer, World, Place, Cover }
internal enum PictureUse { Thumbnail, Preview, Backdrop }
internal sealed record WorldPicture(Guid Id, StoryAccount Account, Guid Entry, PictureKind Kind,
    DateTimeOffset Expires, bool Permitted = false, bool Verified = false, bool Hidden = false,
    bool Adaptation = false, Guid? Edition = null, long? Reveal = null, bool SafeIntroduction = false,
    Connection? Requires = null, Guid? Portrayal = null);
internal sealed record ArtworkChoice(Guid? Picture, string Label, int Width, PictureUse Use);

/// <summary>Pure selection over server-side descriptors. No fetches, image generation, URLs or image bytes.</summary>
internal static class WorldArtwork
{
    public static ArtworkChoice Choose(WorldConnections view, Guid entry, IEnumerable<WorldPicture> candidates,
        PictureUse use, int cssWidth, int density = 1, Guid? preferred = null, bool hidePictures = false,
        bool hideAdaptations = true, Guid? portrayal = null)
    {
        var none = new ArtworkChoice(null, "No picture", 0, use);
        if (hidePictures || !view.Contains(entry) || cssWidth <= 0 || density is < 1 or > 3 || !Enum.IsDefined(use))
        {
            return none;
        }

        var reader = view.Reader;
        var backdrop = use == PictureUse.Backdrop;
        var ceiling = use switch { PictureUse.Thumbnail => 320, PictureUse.Preview => 960, _ => 1920 };
        var width = (int)Math.Min(ceiling, (long)cssWidth * density);
        int Rank(WorldPicture picture)
        {
            if (picture.Account != reader.Account || !view.Contains(picture.Entry) || picture.Id == Guid.Empty ||
                !picture.Permitted || picture.Hidden || picture.Expires <= reader.Now ||
                picture.Adaptation && hideAdaptations || picture.Edition != null && picture.Edition != reader.Edition ||
                (picture.Reveal == null ? !picture.SafeIntroduction : picture.Edition != reader.Edition || picture.Reveal < 0 ||
                    reader.Position == null || reader.Position < picture.Reveal) ||
                picture.Requires != null && !view.Supports(picture.Requires))
            {
                return -1;
            }

            if (picture.Entry != entry && !(backdrop && picture.Kind == PictureKind.Place &&
                view.Links(entry).Any(x => x.To == picture.Entry && x.Fact.Relation is Relation.LivesIn or Relation.WatchesOver or Relation.TakesPlace)))
            {
                return -1;
            }

            if (portrayal != null && picture.Portrayal != null && picture.Portrayal != portrayal)
            {
                return -1;
            }

            var manual = picture.Id == preferred;
            if (backdrop)
            {
                return picture.Kind switch
                {
                    PictureKind.World => manual ? 0 : 1,
                    PictureKind.Place => manual ? 0 : 2,
                    PictureKind.Cover => manual ? 0 : 3,
                    _ => -1
                };
            }

            return picture.Kind switch
            {
                PictureKind.Depiction when picture.Verified => manual ? 0 : 1,
                PictureKind.Illustration when manual => 0,
                PictureKind.Performer when manual && !hideAdaptations && picture.Portrayal != null => 0,
                PictureKind.Place when picture.Verified => manual ? 0 : 1,
                _ => -1
            };
        }
        var eligible = candidates.Select(p => (Picture: p, Rank: Rank(p))).Where(x => x.Rank >= 0)
            .OrderBy(x => x.Rank).ThenBy(x => x.Picture.Id).ToArray();
        if (eligible.Length == 0)
        {
            return none;
        }

        var (picture, rank) = eligible[0];
        if (rank == 1 && !backdrop && eligible.Where(x => x.Rank == 1)
            .Select(x => x.Picture.Portrayal).Distinct().Skip(1).Any())
        {
            return none;
        }

        return new(picture.Id, picture.Kind switch
        {
            PictureKind.Illustration => "Illustration",
            PictureKind.Performer => "Performer portrait",
            PictureKind.Cover => "Owned cover",
            PictureKind.World => "World artwork",
            PictureKind.Place => "Place",
            _ => "Verified depiction"
        }, width, use);
    }
}
