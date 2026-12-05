using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Content.Server.Database.Migrations.Postgres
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
                    sector_persistent_poi_id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    server_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    persistence_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    owner_company = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    balance = table.Column<int>(type: "integer", nullable: false),
                    buy_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    sell_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    control = table.Column<int>(type: "integer", nullable: false),
                    data_version = table.Column<int>(type: "integer", nullable: false),
                    payload = table.Column<string>(type: "text", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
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
