using System;
using LetsLearn.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LetsLearn.Infrastructure.Migrations;

public partial class AddCourseFinalExamAndCertificates : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CourseFinalExams",
            columns: table => new
            {
                CourseId = table.Column<string>(type: "text", nullable: false),
                TopicId = table.Column<Guid>(type: "uuid", nullable: false),
                PassingScorePercent = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                AttemptLimit = table.Column<int>(type: "integer", nullable: false),
                CertificateTitle = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                IssuerName = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CourseFinalExams", x => x.CourseId);
                table.ForeignKey("FK_CourseFinalExams_Courses_CourseId", x => x.CourseId, "Courses", "Id", onDelete: ReferentialAction.Cascade);
                table.ForeignKey("FK_CourseFinalExams_Topics_TopicId", x => x.TopicId, "Topics", "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "CourseCertificates",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CourseId = table.Column<string>(type: "text", nullable: false),
                StudentId = table.Column<Guid>(type: "uuid", nullable: false),
                FinalQuizResponseId = table.Column<Guid>(type: "uuid", nullable: false),
                VerificationCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                CourseTitle = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: false),
                CertificateTitle = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                StudentName = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: false),
                IssuerName = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                ScorePercent = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                IssuedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                RevokedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                RevocationReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CourseCertificates", x => x.Id);
                table.ForeignKey("FK_CourseCertificates_Courses_CourseId", x => x.CourseId, "Courses", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_CourseCertificates_QuizResponses_FinalQuizResponseId", x => x.FinalQuizResponseId, "QuizResponses", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_CourseCertificates_Users_StudentId", x => x.StudentId, "Users", "Id", onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex("IX_CourseCertificates_CourseId_StudentId", "CourseCertificates", new[] { "StudentId", "CourseId" }, unique: true);
        migrationBuilder.CreateIndex("IX_CourseCertificates_FinalQuizResponseId", "CourseCertificates", "FinalQuizResponseId", unique: true);
        migrationBuilder.CreateIndex("IX_CourseCertificates_StudentId", "CourseCertificates", "StudentId");
        migrationBuilder.CreateIndex("IX_CourseCertificates_VerificationCode", "CourseCertificates", "VerificationCode", unique: true);
        migrationBuilder.CreateIndex("IX_CourseFinalExams_TopicId", "CourseFinalExams", "TopicId", unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "CourseCertificates");
        migrationBuilder.DropTable(name: "CourseFinalExams");
    }
}
