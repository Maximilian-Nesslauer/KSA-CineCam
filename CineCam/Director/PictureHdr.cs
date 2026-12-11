namespace CineCam.Director;

/// <summary>
/// The HDR state of the screen for the take log and the window. With HDR the game presents the scene with its HDR tone
/// mapping, but every CineCam picture is an 8-bit SDR picture: the screen grab is converted to sRGB, and the clean grab
/// draws the scene into its own 8-bit image with the SDR tone mapping. So a picture can look different from the screen.
/// </summary>
public static class PictureHdr
{
    /// <summary>The value for the log: "off", "on (format)", or "requested, not active" when the screen cannot show HDR.</summary>
    public static string LogValue(bool setting, bool active, string format) =>
        active ? $"on ({format})" : setting ? "requested, not active" : "off";

    public static string Warning => UiText.MessageText("capture.hdr_warning",
        "HDR is on. The screen shows the scene with the HDR tone mapping, but the pictures are saved as 8-bit SDR pictures, so they can look different from the screen.");
}
