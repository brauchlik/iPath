namespace iPath.Domain.Accounts;

// The profile fields a system setting can make required. The names are the configuration values.
public enum ProfileField
{
    FirstName,
    FamilyName,
    Initials,
    Specialisation,
    Organisation,
    Phone,
    Street,
    PostalCode,
    City,
    Country,
    Title,

    // I1: imported from the legacy profile, not shown or editable in the UI yet.
    Subspecialisation,
    Qualification,
    Position,
}
