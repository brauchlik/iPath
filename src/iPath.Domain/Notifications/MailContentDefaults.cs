namespace iPath.Domain.Notifications;

// NOTIF4: the ONE place of the defaults of the new-case mail's content switches. An absent stored value (every community and profile saved before) reads as
// these. Flip a constant here to change a default; nothing else in the code names a default.
//   CommunityCaseContentInMails: the community lets the mail carry the case description ("Case content in mails").
//   CommunityCaseTitleInSubject: the subject names the case title ("Case title in the subject"); data-protection relevant, the admin help says so.
//   UserIncludesCaseContent:     a person who gets the mail wants the description in it ("Include the case description in the mail"); counts only while the
//                                community allows it, and for a person's group without an own choice the profile default counts.
// A value equal to the default is not stored (SetCaseTitleInMailSubject, SetCaseContentInMails, the profile option): a community or person that "saved on" while the default was on
// keeps FOLLOWING the default, so flipping a constant flips everybody who never chose differently. That is intended; an explicit different choice is kept.
public static class MailContentDefaults
{
    public const bool CommunityCaseContentInMails = true;

    public const bool CommunityCaseTitleInSubject = true;

    public const bool UserIncludesCaseContent = true;
}
