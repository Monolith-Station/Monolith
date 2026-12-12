using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Content.Server.Database.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class SectorPersistentPoi : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sector_persistent_poi",
                columns: table => new
                {
                    sector_persistent_poi_id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    server_id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    persistence_key = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    owner_company = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    balance = table.Column<int>(type: "INTEGER", nullable: false),
                    buy_enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    sell_enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    control = table.Column<int>(type: "INTEGER", nullable: false),
                    data_version = table.Column<int>(type: "INTEGER", nullable: false),
                    payload = table.Column<string>(type: "TEXT", nullable: false),
                    updated_at = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sector_persistent_poi", x => x.sector_persistent_poi_id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_sector_persistent_poi_server_id_persistence_key",
                table: "sector_persistent_poi",
                columns: new[] { "server_id", "persistence_key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sector_persistent_poi");
        }
    }
}
