namespace MediaEngine.Web.Components;

internal static class WorldDraftWording
{
    public static string Key(string? code) => code switch
    {
        "Device" => "WorldCheck_Device",
        "Lan" => "WorldCheck_Lan",
        "Hosted" => "WorldCheck_Hosted",
        "Ready" => "WorldCheck_Ready",
        "Unsupported" => "WorldCheck_Unsupported",
        "Passed" => "WorldCheck_Passed",
        "Evidence" => "WorldCheck_Evidence",
        "Model" => "WorldCheck_Model",
        "Busy" => "WorldCheck_Busy",
        "Unknown" => "WorldCheck_Unknown",
        "Unsent" => "WorldCheck_Unsent",
        "Rejected" => "WorldCheck_Rejected",
        "Invalid" => "WorldCheck_Invalid",
        "Expired" => "WorldCheck_Expired",
        _ => "WorldCheck_Check"
    };
}
