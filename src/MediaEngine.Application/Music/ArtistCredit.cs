namespace MediaEngine.Application.Music;

/// <summary>Whether a credited artist is a main artist of a song or featured on it.</summary>
public enum ArtistCreditRole
{
    Main,
    Featured,
}

/// <summary>One artist credited on a song.</summary>
public sealed record ArtistCredit(string Name, ArtistCreditRole Role);
