namespace SlideConverter;

public enum ErrorKind
{
    None,
    EngineMissing,
    FileMissing,
    NameHasBrackets,
    CompanionFolderMissing,
    MrxsFolderMissing,
    NameNeedsSimpleCharacters,
    Unsupported,
    NotEnoughSpace,
    OutOfMemory,
    TimedOut,
    CheckFailed,
    CouldNotWrite,
    EngineFailed,
    Cancelled,
    SlideTooLarge,
    NoPixelSize,
    DicomTooLarge,
}

/// <summary>Every failure in plain words: what happened and the one thing to do (catalogue of mockup 11).</summary>
public static class PlainWords
{
    public static (string Title, string Action) For(ErrorKind kind) => kind switch
    {
        ErrorKind.EngineMissing => ("A converter part is missing.", "Open the setup and download the parts, or install them from a file."),
        ErrorKind.FileMissing => ("The file is not there any more.", "Check that the drive or share is still connected, then add the file again."),
        ErrorKind.NameHasBrackets => ("The file or folder name contains [ or ].", "Rename the file or its folder without square brackets and add it again."),
        ErrorKind.CompanionFolderMissing => ("The folder that belongs to this .vsi file is missing.", "Copy the .vsi file together with its folder (named like the file, with an underscore before and after) and add it again."),
        ErrorKind.MrxsFolderMissing => ("The folder that belongs to this .mrxs file is missing.", "Copy the .mrxs file together with its folder (named like the file, without the .mrxs) and add it again."),
        ErrorKind.NameNeedsSimpleCharacters => ("The file or folder name has characters that the VSI reader cannot handle on this PC.", "Copy the .vsi file with its folder to a folder whose path has only letters, digits and spaces, then add it again."),
        ErrorKind.Unsupported => ("This file could not be read as a Slide Scan.", "Check that the file is complete and not damaged. If it opens in the scanner's own viewer, tell the iPath team the scanner model."),
        ErrorKind.NotEnoughSpace => ("There is not enough free space for this Slide Scan.", "Free some space, or choose another folder to save in, then try again."),
        ErrorKind.OutOfMemory => ("The computer ran out of memory.", "Close other programs and try again. Very large Slide Scans need a PC with more memory."),
        ErrorKind.TimedOut => ("The conversion took too long and was stopped.", "Try again with only this Slide Scan. If it happens again, the file may be damaged."),
        ErrorKind.CheckFailed => ("The converted file did not pass the check, so it was thrown away.", "Try again. If it fails again, tell the iPath team."),
        ErrorKind.CouldNotWrite => ("The converted file could not be saved.", "Check that the folder exists and that you may write to it, then try again."),
        ErrorKind.EngineFailed => ("The conversion stopped with an error.", "Try again. If it fails again, press Details and send the text to the iPath team."),
        ErrorKind.NoPixelSize => ("DICOM needs the pixel size of the scan, and this file does not give one.", "Make an iPath file instead (Settings, Result), or ask the person who made the scan to export it with its pixel size."),
        ErrorKind.DicomTooLarge => ("This Slide Scan is too big for DICOM files made here.", "The limit is about four million picture tiles in the biggest zoom level. Ask the person who made the scan for a smaller area of the slide."),
        ErrorKind.Cancelled => ("Stopped.", "Nothing was saved."),
        ErrorKind.SlideTooLarge => ("This Slide Scan is too big for iPath.", "iPath takes slides up to a million pixels on a side and about 250,000 picture tiles. Ask the person who made the scan for a smaller area of the slide."),
        _ => ("", ""),
    };
}
