using iPath.Domain.Common;

namespace iPath.Domain.Cases;

// WSI1: the Slide Scan upload (a file stored as kind Wsi) is switched on per community or group, default off. The code is stable: the Slide Converter and other clients match on it.
public static class SlideScanErrors
{
    public static readonly Error NotEnabled = Error.Forbidden(
        "Slides.NotEnabled",
        "Slide Scan upload is not switched on for this community or group. Ask your administrator.");
}
