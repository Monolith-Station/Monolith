using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Content.Server.Database.Migrations.Sqlite
{
    // Mono
    public partial class SectorCharacterCustody : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "character_key",
                table: "profile",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.Sql("""
                UPDATE profile SET character_key =
                    hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-4' || substr(hex(randomblob(2)), 2) ||
                    '-' || substr('89AB', 1 + (random() & 3), 1) || substr(hex(randomblob(2)), 2) || '-' || hex(randomblob(6));
                """);

            migrationBuilder.AddUniqueConstraint(
                name: "ak_profile_character_key",
                table: "profile",
                column: "character_key");

            migrationBuilder.CreateTable(
                name: "sector_character_custody",
                columns: table => new
                {
                    character_key = table.Column<Guid>(type: "TEXT", nullable: false),
                    server_id = table.Column<string>(type: "TEXT", nullable: false),
                    persistence_key = table.Column<string>(type: "TEXT", nullable: false),
                    berth_key = table.Column<Guid>(type: "TEXT", nullable: false),
                    kind = table.Column<string>(type: "TEXT", nullable: false),
                    company_id = table.Column<string>(type: "TEXT", nullable: false),
                    state = table.Column<string>(type: "TEXT", nullable: false),
                    revision = table.Column<long>(type: "INTEGER", nullable: false),
                    claim_token = table.Column<Guid>(type: "TEXT", nullable: true),
                    claim_round = table.Column<int>(type: "INTEGER", nullable: true),
                    payload_version = table.Column<int>(type: "INTEGER", nullable: false),
                    body_payload = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sector_character_custody", x => x.character_key);
                    table.ForeignKey(
                        name: "FK_sector_character_custody_profile_profile_id",
                        column: x => x.character_key,
                        principalTable: "profile",
                        principalColumn: "character_key",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_sector_character_custody_server_id_persistence_key_berth_key",
                table: "sector_character_custody",
                columns: new[] { "server_id", "persistence_key", "berth_key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sector_character_custody");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_profile_character_key",
                table: "profile");

            migrationBuilder.DropColumn(
                name: "character_key",
                table: "profile");
        }
    }
}
