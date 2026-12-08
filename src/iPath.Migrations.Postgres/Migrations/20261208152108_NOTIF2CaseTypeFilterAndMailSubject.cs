using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class NOTIF2CaseTypeFilterAndMailSubject : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Nothing to change in the schema: NotificationCaseTypes and MailLanguage are new properties inside the profile json column, CaseDetailsInMailSubject one inside the community settings json column (absent reads as empty, English and on). This migration only moves the model snapshot.
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
