using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Analytics.Api.Features.Warehouse.Migrations
{
    /// <inheritdoc />
    public partial class InitialWarehouse : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "dw");

            migrationBuilder.EnsureSchema(
                name: "etl");

            migrationBuilder.CreateTable(
                name: "DimDate",
                schema: "dw",
                columns: table => new
                {
                    DateKey = table.Column<int>(type: "int", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Year = table.Column<short>(type: "smallint", nullable: false),
                    Quarter = table.Column<byte>(type: "tinyint", nullable: false),
                    Month = table.Column<byte>(type: "tinyint", nullable: false),
                    Day = table.Column<byte>(type: "tinyint", nullable: false),
                    DayOfWeek = table.Column<byte>(type: "tinyint", nullable: false),
                    IsWeekend = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DimDate", x => x.DateKey);
                });

            migrationBuilder.CreateTable(
                name: "Run",
                schema: "etl",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Source = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    FinishedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowsRead = table.Column<int>(type: "int", nullable: false),
                    SourceRowCount = table.Column<long>(type: "bigint", nullable: true),
                    Status = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    Error = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Run", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Watermark",
                schema: "etl",
                columns: table => new
                {
                    Source = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: false),
                    LastVersion = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Watermark", x => x.Source);
                });

            migrationBuilder.CreateTable(
                name: "FactOrder",
                schema: "dw",
                columns: table => new
                {
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedDateKey = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    PaidAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Status = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    Total = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                    ItemCount = table.Column<int>(type: "int", nullable: false),
                    Units = table.Column<int>(type: "int", nullable: false),
                    IsSynthetic = table.Column<bool>(type: "bit", nullable: false),
                    SourceVersion = table.Column<long>(type: "bigint", nullable: false),
                    LoadedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FactOrder", x => x.OrderId);
                    table.ForeignKey(
                        name: "FK_FactOrder_DimDate_CreatedDateKey",
                        column: x => x.CreatedDateKey,
                        principalSchema: "dw",
                        principalTable: "DimDate",
                        principalColumn: "DateKey");
                });

            migrationBuilder.CreateTable(
                name: "FactPayment",
                schema: "dw",
                columns: table => new
                {
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedDateKey = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    SettledAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Status = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: false),
                    WasUnknown = table.Column<bool>(type: "bit", nullable: false),
                    IsSynthetic = table.Column<bool>(type: "bit", nullable: false),
                    SourceVersion = table.Column<long>(type: "bigint", nullable: false),
                    LoadedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FactPayment", x => x.PaymentId);
                    table.ForeignKey(
                        name: "FK_FactPayment_DimDate_CreatedDateKey",
                        column: x => x.CreatedDateKey,
                        principalSchema: "dw",
                        principalTable: "DimDate",
                        principalColumn: "DateKey");
                });

            migrationBuilder.CreateTable(
                name: "FactOrderLine",
                schema: "dw",
                columns: table => new
                {
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LineNumber = table.Column<int>(type: "int", nullable: false),
                    Sku = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    UnitPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    LineTotal = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    IsSynthetic = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FactOrderLine", x => new { x.OrderId, x.LineNumber });
                    table.ForeignKey(
                        name: "FK_FactOrderLine_FactOrder_OrderId",
                        column: x => x.OrderId,
                        principalSchema: "dw",
                        principalTable: "FactOrder",
                        principalColumn: "OrderId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DimDate_Date",
                schema: "dw",
                table: "DimDate",
                column: "Date",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FactOrder_CreatedAt",
                schema: "dw",
                table: "FactOrder",
                column: "CreatedAt")
                .Annotation("SqlServer:Include", new[] { "Status", "Total", "CustomerId", "PaidAt", "IsSynthetic" });

            migrationBuilder.CreateIndex(
                name: "IX_FactOrder_CreatedDateKey",
                schema: "dw",
                table: "FactOrder",
                column: "CreatedDateKey");

            migrationBuilder.CreateIndex(
                name: "IX_FactPayment_CreatedAt",
                schema: "dw",
                table: "FactPayment",
                column: "CreatedAt")
                .Annotation("SqlServer:Include", new[] { "Status", "Amount", "WasUnknown", "IsSynthetic" });

            migrationBuilder.CreateIndex(
                name: "IX_FactPayment_CreatedDateKey",
                schema: "dw",
                table: "FactPayment",
                column: "CreatedDateKey");

            migrationBuilder.CreateIndex(
                name: "IX_FactPayment_OrderId",
                schema: "dw",
                table: "FactPayment",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_Run_Source_StartedAt",
                schema: "etl",
                table: "Run",
                columns: new[] { "Source", "StartedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FactOrderLine",
                schema: "dw");

            migrationBuilder.DropTable(
                name: "FactPayment",
                schema: "dw");

            migrationBuilder.DropTable(
                name: "Run",
                schema: "etl");

            migrationBuilder.DropTable(
                name: "Watermark",
                schema: "etl");

            migrationBuilder.DropTable(
                name: "FactOrder",
                schema: "dw");

            migrationBuilder.DropTable(
                name: "DimDate",
                schema: "dw");
        }
    }
}
