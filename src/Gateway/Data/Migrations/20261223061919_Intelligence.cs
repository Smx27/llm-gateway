using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Gateway.Data.Migrations
{
    /// <inheritdoc />
    public partial class Intelligence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CacheMode",
                table: "Settings",
                type: "TEXT",
                nullable: false,
                defaultValue: "off");

            migrationBuilder.AddColumn<int>(
                name: "CacheTtlMinutes",
                table: "Settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 60);

            migrationBuilder.AddColumn<string>(
                name: "CaptureMode",
                table: "Settings",
                type: "TEXT",
                nullable: false,
                defaultValue: "off");

            migrationBuilder.AddColumn<int>(
                name: "CaptureRetentionHours",
                table: "Settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 24);

            migrationBuilder.AddColumn<int>(
                name: "EmbeddingModelId",
                table: "Settings",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PersonalDataAction",
                table: "Settings",
                type: "TEXT",
                nullable: false,
                defaultValue: "off");

            migrationBuilder.AddColumn<string>(
                name: "SecretAction",
                table: "Settings",
                type: "TEXT",
                nullable: false,
                defaultValue: "off");

            migrationBuilder.AddColumn<double>(
                name: "SemanticThreshold",
                table: "Settings",
                type: "REAL",
                nullable: false,
                defaultValue: 0.94999999999999996);

            migrationBuilder.AddColumn<string>(
                name: "Cache",
                table: "Requests",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Captured",
                table: "Requests",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Category",
                table: "Requests",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Redactions",
                table: "Requests",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "Embedding",
                table: "Deployments",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "CacheMode",
                table: "Aliases",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Classify",
                table: "Aliases",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "BenchmarkRuns",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Time = table.Column<long>(type: "INTEGER", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    Total = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BenchmarkRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BenchmarkTests",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Category = table.Column<string>(type: "TEXT", nullable: false),
                    Prompt = table.Column<string>(type: "TEXT", nullable: false),
                    Check = table.Column<string>(type: "TEXT", nullable: false),
                    Expected = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BenchmarkTests", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Captures",
                columns: table => new
                {
                    RequestId = table.Column<string>(type: "TEXT", nullable: false),
                    Time = table.Column<long>(type: "INTEGER", nullable: false),
                    Payload = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Captures", x => x.RequestId);
                });

            migrationBuilder.CreateTable(
                name: "Strategies",
                columns: table => new
                {
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Quota = table.Column<double>(type: "REAL", nullable: false),
                    Speed = table.Column<double>(type: "REAL", nullable: false),
                    Cost = table.Column<double>(type: "REAL", nullable: false),
                    Reliability = table.Column<double>(type: "REAL", nullable: false),
                    Priority = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Strategies", x => x.Name);
                });

            migrationBuilder.CreateTable(
                name: "BenchmarkResult",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    BenchmarkRunId = table.Column<int>(type: "INTEGER", nullable: false),
                    Model = table.Column<string>(type: "TEXT", nullable: false),
                    Test = table.Column<string>(type: "TEXT", nullable: false),
                    Category = table.Column<string>(type: "TEXT", nullable: false),
                    Outcome = table.Column<string>(type: "TEXT", nullable: false),
                    LatencyMs = table.Column<long>(type: "INTEGER", nullable: false),
                    OutputTokens = table.Column<long>(type: "INTEGER", nullable: false),
                    CostUsd = table.Column<double>(type: "REAL", nullable: false),
                    Output = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BenchmarkResult", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BenchmarkResult_BenchmarkRuns_BenchmarkRunId",
                        column: x => x.BenchmarkRunId,
                        principalTable: "BenchmarkRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BenchmarkResult_BenchmarkRunId",
                table: "BenchmarkResult",
                column: "BenchmarkRunId");

            migrationBuilder.CreateIndex(
                name: "IX_Captures_Time",
                table: "Captures",
                column: "Time");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BenchmarkResult");

            migrationBuilder.DropTable(
                name: "BenchmarkTests");

            migrationBuilder.DropTable(
                name: "Captures");

            migrationBuilder.DropTable(
                name: "Strategies");

            migrationBuilder.DropTable(
                name: "BenchmarkRuns");

            migrationBuilder.DropColumn(
                name: "CacheMode",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "CacheTtlMinutes",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "CaptureMode",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "CaptureRetentionHours",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "EmbeddingModelId",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "PersonalDataAction",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "SecretAction",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "SemanticThreshold",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "Cache",
                table: "Requests");

            migrationBuilder.DropColumn(
                name: "Captured",
                table: "Requests");

            migrationBuilder.DropColumn(
                name: "Category",
                table: "Requests");

            migrationBuilder.DropColumn(
                name: "Redactions",
                table: "Requests");

            migrationBuilder.DropColumn(
                name: "Embedding",
                table: "Deployments");

            migrationBuilder.DropColumn(
                name: "CacheMode",
                table: "Aliases");

            migrationBuilder.DropColumn(
                name: "Classify",
                table: "Aliases");
        }
    }
}
