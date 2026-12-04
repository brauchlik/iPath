using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AdminP1ProfileAndGroupJson : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Data",
                table: "UserProfiles",
                type: "TEXT",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<string>(
                name: "Settings",
                table: "Groups",
                type: "TEXT",
                nullable: false,
                defaultValue: "{}");
            migrationBuilder.Sql(@"UPDATE ""UserProfiles"" SET ""Data"" = json_object('FirstName', ""FirstName"", 'FamilyName', ""FamilyName"", 'Initials', ""Initials"", 'Specialisation', ""Specialisation"", 'IsConsultant', json('false'), 'Organisation', ""Organisation"", 'Street', ""Street"", 'PostalCode', ""PostalCode"", 'City', ""City"", 'Country', ""Country"", 'Phone', ""Phone"", 'Title', ""Title"");");

            migrationBuilder.Sql(@"UPDATE ""Groups"" SET ""Settings"" = json_object('Description', ""Description"", 'BlindOpinions', ""BlindOpinions"");");

            migrationBuilder.DropColumn(
                name: "City",
                table: "UserProfiles");

            migrationBuilder.DropColumn(
                name: "Country",
                table: "UserProfiles");

            migrationBuilder.DropColumn(
                name: "FamilyName",
                table: "UserProfiles");

            migrationBuilder.DropColumn(
                name: "FirstName",
                table: "UserProfiles");

            migrationBuilder.DropColumn(
                name: "Initials",
                table: "UserProfiles");

            migrationBuilder.DropColumn(
                name: "Organisation",
                table: "UserProfiles");

            migrationBuilder.DropColumn(
                name: "Phone",
                table: "UserProfiles");

            migrationBuilder.DropColumn(
                name: "PostalCode",
                table: "UserProfiles");

            migrationBuilder.DropColumn(
                name: "Specialisation",
                table: "UserProfiles");

            migrationBuilder.DropColumn(
                name: "Street",
                table: "UserProfiles");

            migrationBuilder.DropColumn(
                name: "Title",
                table: "UserProfiles");

            migrationBuilder.DropColumn(
                name: "BlindOpinions",
                table: "Groups");

            migrationBuilder.DropColumn(
                name: "Description",
                table: "Groups");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "City",
                table: "UserProfiles",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Country",
                table: "UserProfiles",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FamilyName",
                table: "UserProfiles",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FirstName",
                table: "UserProfiles",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Initials",
                table: "UserProfiles",
                type: "TEXT",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Organisation",
                table: "UserProfiles",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Phone",
                table: "UserProfiles",
                type: "TEXT",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PostalCode",
                table: "UserProfiles",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Specialisation",
                table: "UserProfiles",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Street",
                table: "UserProfiles",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Title",
                table: "UserProfiles",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BlindOpinions",
                table: "Groups",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Description",
                table: "Groups",
                type: "TEXT",
                maxLength: 200,
                nullable: true);
            migrationBuilder.Sql(@"UPDATE ""UserProfiles"" SET ""FirstName"" = json_extract(""Data"", '$.FirstName'), ""FamilyName"" = json_extract(""Data"", '$.FamilyName'), ""Initials"" = json_extract(""Data"", '$.Initials'), ""Specialisation"" = json_extract(""Data"", '$.Specialisation'), ""Organisation"" = json_extract(""Data"", '$.Organisation'), ""Phone"" = json_extract(""Data"", '$.Phone'), ""Street"" = json_extract(""Data"", '$.Street'), ""PostalCode"" = json_extract(""Data"", '$.PostalCode'), ""City"" = json_extract(""Data"", '$.City'), ""Country"" = json_extract(""Data"", '$.Country'), ""Title"" = json_extract(""Data"", '$.Title');");

            migrationBuilder.Sql(@"UPDATE ""Groups"" SET ""Description"" = json_extract(""Settings"", '$.Description'), ""BlindOpinions"" = COALESCE(json_extract(""Settings"", '$.BlindOpinions'), 'Optional');");

            migrationBuilder.DropColumn(
                name: "Data",
                table: "UserProfiles");

            migrationBuilder.DropColumn(
                name: "Settings",
                table: "Groups");
        }
    }
}
