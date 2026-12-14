using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LetsLearn.Infrastructure.Migrations
{
    public partial class AddAssignmentExtractionManifest : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExtractionManifestJson",
                table: "AiAssignmentGradingJobs",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'[]'::jsonb");

            migrationBuilder.AddColumn<string>(
                name: "ProcessingStage",
                table: "AiAssignmentGradingJobs",
                type: "character varying(240)",
                maxLength: 240,
                nullable: false,
                defaultValue: "queued");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "ExtractionManifestJson", table: "AiAssignmentGradingJobs");
            migrationBuilder.DropColumn(name: "ProcessingStage", table: "AiAssignmentGradingJobs");
        }
    }
}
