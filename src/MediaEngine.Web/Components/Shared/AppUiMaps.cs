namespace MediaEngine.Web.Components.Shared;

internal static class AppUiMaps
{
    public static AppColor ToAppColor(AppUiTone tone) => tone switch
    {
        AppUiTone.Primary => AppColor.Primary,
        AppUiTone.Info => AppColor.Info,
        AppUiTone.Success => AppColor.Success,
        AppUiTone.Warning => AppColor.Warning,
        AppUiTone.Error => AppColor.Error,
        _ => AppColor.Default,
    };

    public static AppVariant ToAppVariant(AppButtonStyle style) => style switch
    {
        AppButtonStyle.Filled => AppVariant.Filled,
        AppButtonStyle.Text => AppVariant.Text,
        _ => AppVariant.Outlined,
    };

    public static string SizeClass(AppControlSize size) =>
        $"app-control--{size.ToString().ToLowerInvariant()}";

    public static string ToneClass(AppUiTone tone) =>
        $"app-tone--{tone.ToString().ToLowerInvariant()}";
}
