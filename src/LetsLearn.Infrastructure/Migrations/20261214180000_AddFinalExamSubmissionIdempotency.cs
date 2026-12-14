using LetsLearn.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LetsLearn.Infrastructure.Migrations;

public partial class AddFinalExamSubmissionIdempotency : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "IdempotencyKey",
            table: "QuizResponses",
            type: "character varying(80)",
            maxLength: 80,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_QuizResponses_StudentId_TopicId_IdempotencyKey",
            table: "QuizResponses",
            columns: new[] { "StudentId", "TopicId", "IdempotencyKey" },
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_QuizResponses_StudentId_TopicId_IdempotencyKey",
            table: "QuizResponses");

        migrationBuilder.DropColumn(name: "IdempotencyKey", table: "QuizResponses");
    }
}
