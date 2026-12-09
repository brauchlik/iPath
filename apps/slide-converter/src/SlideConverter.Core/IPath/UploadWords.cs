namespace SlideConverter;

/// <summary>What the user is told when sending fails (mockups 08 and 11). One kind per cause; the server's text is never shown.</summary>
public enum UploadError
{
    None,
    LinkRefused,
    LinkThrottled,
    SlideUploadOff,
    OverFileLimit,
    OverQuota,
    TooManyImages,
    BadFileName,
    PendingLimit,
    StorageFull,
    TooManyAtOnce,
    ReadOnly,
    Unreachable,
    ArrivedDifferent,
    NotASlide,
    FileGone,
    /// <summary>The file is not the one the converter wrote (size or time differ): nothing is sent.</summary>
    FileChanged,
    /// <summary>iPath stored a file whose hash or kind is not what was sent: it is there and cannot be removed from here.</summary>
    StoredDifferent,
    Unexpected,
    /// <summary>The web server in front of iPath (or iPath itself) refuses a request (one piece of the upload) this big: HTTP 413. Added last so stored numbers keep their meaning.</summary>
    OverServerLimit,
}

/// <param name="Transient">Wait and try again by itself.</param>
/// <param name="StopsAll">Nothing is sent against this answer: stop every upload and keep the records.</param>
public sealed record UploadProblem(UploadError Kind, string Title, string Action, bool Transient, bool StopsAll);

public static class UploadWords
{
    public static UploadProblem For(UploadError kind) => kind switch
    {
        UploadError.LinkRefused => new(kind, "iPath did not accept this link.", "It may have run out (links last 24 hours), been withdrawn on the case page, or the case or your rights may have changed. Ask the person who made it for a new link, or make one on the case page. What was already sent stays in iPath for 48 hours: paste a new link for the same case to continue.", false, true),
        UploadError.LinkThrottled => new(kind, "iPath asked to wait.", "Too many tries with a wrong link came from this network. The converter tries again by itself.", true, false),
        UploadError.SlideUploadOff => new(kind, "Slide upload is not switched on for this community or group.", "Ask your administrator.", false, true),
        UploadError.OverFileLimit => new(kind, "This file is over the size limit of iPath.", "It was saved here but not sent. Convert it again with \"Smaller\" quality, or ask your administrator to raise the limit.", false, false),
        UploadError.OverQuota => new(kind, "The upload limit is used up.", "The storage or daily limit of the person who made the link does not allow this file. Try again tomorrow, free space in iPath, or ask your administrator.", false, false),
        UploadError.TooManyImages => new(kind, "This case cannot take more files.", "Open the case in iPath and remove a file, or use another case.", false, false),
        UploadError.BadFileName => new(kind, "iPath did not accept the name of this file.", "Rename the Slide Scan (it may be too long or contain unusual characters) and send it again.", false, false),
        UploadError.PendingLimit => new(kind, "iPath holds too many unfinished uploads for this person.", "Finish or cancel some first (half uploads are removed after 48 hours), then try again.", false, false),
        UploadError.StorageFull => new(kind, "iPath has no room for this file right now.", "The converter tries again by itself (every minute) and continues from the last sent piece. If this lasts, tell your administrator.", true, false),
        UploadError.TooManyAtOnce => new(kind, "Waiting for a free place.", "iPath allows only a few uploads at the same time for this person, and they are in use (maybe in the browser). This one starts when a place is free.", true, false),
        UploadError.ReadOnly => new(kind, "iPath is being maintained and takes no new files right now.", "Sending continues by itself when it is back.", true, false),
        UploadError.Unreachable => new(kind, "iPath cannot be reached.", "Check your network. The converter tries again by itself and continues from the last sent piece. Converting still works.", true, false),
        UploadError.ArrivedDifferent => new(kind, "iPath received a different file than the one sent.", "The copy in iPath was not kept and the file was sent again, with the same result. Check the network and the disk, then try again.", false, false),
        UploadError.NotASlide => new(kind, "iPath did not accept this file as a Slide Scan.", "It was not kept. Open Details and send the text to the iPath team.", false, false),
        UploadError.FileGone => new(kind, "The converted file is not there any more.", "Convert the Slide Scan again.", false, false),
        UploadError.FileChanged => new(kind, "The file changed since it was converted.", "Convert the Slide Scan again. Nothing was sent.", false, false),
        UploadError.StoredDifferent => new(kind, "iPath stored a file that differs from the one sent.", "Open the case in iPath and delete that file there, then send the Slide Scan again if you still need it.", false, false),
        UploadError.OverServerLimit => new(kind, "The web server in front of iPath refused a piece of the file.", "The file is sent in pieces (usually 8 MB each) and this web server allows less per request. Ask the administrator of this iPath: its web server must accept requests of up to 64 MB for uploads, or the size of the pieces must be set lower (1 to 3 MB). The file is saved here.", false, false),
        UploadError.Unexpected => new(kind, "iPath answered something unexpected.", "Try again. If it happens again, press Details and send the text to the iPath team.", false, false),
        _ => new(UploadError.None, "", "", false, false),
    };

    /// <summary>
    /// The server removed the half upload for these (or it is useless): the record goes too, so a restart does not send the file
    /// again (api-for-ui 7x: kept for quota, too many files, an ended link, storage; removed for a bad hash, not a slide, a lost right).
    /// </summary>
    public static bool DropsRecord(UploadError kind) =>
        kind is UploadError.NotASlide or UploadError.OverFileLimit or UploadError.BadFileName or UploadError.ArrivedDifferent or UploadError.FileGone or UploadError.FileChanged;

    /// <summary>Maps an answer of iPath to a cause. Switches on the code, never on text (api-for-ui: the codes are stable).</summary>
    public static UploadProblem Classify(IPathException e)
    {
        if (e.Network)
        {
            return For(UploadError.Unreachable);
        }
        var kind = e.Code switch
        {
            "UploadLink.Refused" => UploadError.LinkRefused,
            "UploadLink.Throttled" => UploadError.LinkThrottled,
            "Slides.NotEnabled" => UploadError.SlideUploadOff,
            "Image.TooLarge" => UploadError.OverFileLimit,
            "Upload.QuotaExceeded" => UploadError.OverQuota,
            "Case.TooManyImages" => UploadError.TooManyImages,
            "Image.FileNameInvalid" => UploadError.BadFileName,
            "Upload.PendingLimit" => UploadError.PendingLimit,
            "Upload.StorageFull" => UploadError.StorageFull,
            "Upload.TooManyAtOnce" => UploadError.TooManyAtOnce,
            "Upload.ChunkTooSlow" or "Upload.ChunkHashMismatch" => UploadError.Unreachable,
            "System.ReadOnly" => UploadError.ReadOnly,
            "UploadLink.SlidesOnly" => UploadError.NotASlide,
            "Upload.HashMismatch" => UploadError.ArrivedDifferent,
            _ when e.Status == 413 => UploadError.OverServerLimit,
            _ when e.Status == 429 => UploadError.TooManyAtOnce,
            _ when e.Status is >= 500 and < 600 => UploadError.Unreachable,
            _ => UploadError.Unexpected,
        };
        return For(kind);
    }
}
