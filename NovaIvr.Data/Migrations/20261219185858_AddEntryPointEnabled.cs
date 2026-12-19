using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NovaIvr.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddEntryPointEnabled : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Enabled",
                table: "EntryPoint",
                type: "bit",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Enabled",
                table: "EntryPoint");
        }
    }
}
