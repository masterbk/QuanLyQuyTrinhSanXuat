using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HCP.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class IndexNhatKyVaDonHangNhan : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_SyncOutbox_TenantId_CreatedAtUtc",
                table: "SyncOutbox",
                columns: new[] { "TenantId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_DonHangNhan_TenantId_NgayGiao",
                table: "DonHangNhan",
                columns: new[] { "TenantId", "NgayGiao" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SyncOutbox_TenantId_CreatedAtUtc",
                table: "SyncOutbox");

            migrationBuilder.DropIndex(
                name: "IX_DonHangNhan_TenantId_NgayGiao",
                table: "DonHangNhan");
        }
    }
}
