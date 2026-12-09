using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class NOTIF4MailContentSwitches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Nothing to change in the schema: CaseTitleInMailSubject and CaseContentInMails are new properties inside the community's settings json column and EmailIncludesCaseContent one inside the profile json column (an absent value reads as the default in MailContentDefaults); the group's own choice lives in two more bits of the existing Sources integer. This migration only moves the model snapshot.
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
