using ClosedXML.Excel;
using Magazing.Application.Services.Common;
using Magazing.Application.DTOs.Catalog;
using Magazing.Application.DTOs.Inventory;
using Magazing.Application.DTOs.Reports;
using Magazing.Application.Services.Inventory;
using Magazing.Application.Services;

namespace Magazing.Infrastructure.Adapters.Services;

public class ExcelReportService : IExcelReportService
{
    private const string MoneyFormat = "\"S/\" #,##0.00";
    private const string CostFormat = "\"S/\" #,##0.0000";
    private const string QuantityFormat = "#,##0.###";
    private const string PercentFormat = "0.00\"%\"";
    private const string DateFormat = "dd/mm/yyyy";
    private const string DateTimeFormat = "dd/mm/yyyy hh:mm";

    public byte[] BuildSalesReport(SalesReportDto report, string subtitle, string groupBy)
    {
        using var workbook = new XLWorkbook();
        var worksheet = workbook.Worksheets.Add("Ventas");

        var headers = new[] { "Periodo", "Comprobantes", "Op. gravada", "IGV", "Total", "Costo", "Utilidad", "Margen" };
        WriteTitle(worksheet, "Reporte de ventas", subtitle, headers.Length);
        WriteHeaders(worksheet, headers);

        var row = 4;
        foreach (var item in report.Rows)
        {
            worksheet.Cell(row, 1).Value = item.Period.ToDateTime(TimeOnly.MinValue);
            worksheet.Cell(row, 2).Value = item.Count;
            worksheet.Cell(row, 3).Value = item.Subtotal;
            worksheet.Cell(row, 4).Value = item.TaxAmount;
            worksheet.Cell(row, 5).Value = item.Total;
            worksheet.Cell(row, 6).Value = item.Cost;
            worksheet.Cell(row, 7).Value = item.GrossProfit;
            worksheet.Cell(row, 8).Value = Margin(item.GrossProfit, item.Subtotal);
            row++;
        }

        CreateTable(worksheet, row - 1, headers.Length, "TablaVentas");

        var totals = report.Totals;
        worksheet.Cell(row, 1).Value = "Total";
        worksheet.Cell(row, 2).Value = totals.Count;
        worksheet.Cell(row, 3).Value = totals.Subtotal;
        worksheet.Cell(row, 4).Value = totals.TaxAmount;
        worksheet.Cell(row, 5).Value = totals.Total;
        worksheet.Cell(row, 6).Value = totals.Cost;
        worksheet.Cell(row, 7).Value = totals.GrossProfit;
        worksheet.Cell(row, 8).Value = Margin(totals.GrossProfit, totals.Subtotal);
        StyleTotalRow(worksheet, row, 1, headers.Length);

        worksheet.Range(4, 1, row - 1, 1).Style.NumberFormat.Format = groupBy == "month" ? "mmm yyyy" : DateFormat;
        worksheet.Range(4, 3, row, 7).Style.NumberFormat.Format = MoneyFormat;
        worksheet.Range(4, 8, row, 8).Style.NumberFormat.Format = PercentFormat;
        worksheet.Columns().AdjustToContents();

        return ToBytes(workbook);
    }

    public byte[] BuildStockReport(string subtitle, StockSummaryDto summary, IReadOnlyList<StockItemDto> items)
    {
        using var workbook = new XLWorkbook();
        var worksheet = workbook.Worksheets.Add("Stock");

        var headers = new[] { "SKU", "Producto", "Categoría", "Unidad", "Stock", "Mínimo", "Máximo", "Costo prom.", "Valor", "Estado" };
        WriteTitle(worksheet, "Stock valorizado", subtitle, headers.Length);
        WriteHeaders(worksheet, headers);

        var row = 4;
        foreach (var item in items)
        {
            worksheet.Cell(row, 1).Value = item.Sku;
            worksheet.Cell(row, 2).Value = item.ProductName;
            worksheet.Cell(row, 3).Value = item.CategoryName;
            worksheet.Cell(row, 4).Value = item.UnitCode;
            worksheet.Cell(row, 5).Value = item.Quantity;
            worksheet.Cell(row, 6).Value = item.MinStock;
            worksheet.Cell(row, 7).Value = item.MaxStock is { } max ? max : Blank.Value;
            worksheet.Cell(row, 8).Value = item.AverageCost;
            worksheet.Cell(row, 9).Value = item.StockValue;
            worksheet.Cell(row, 10).Value = StatusLabel(item.Status);
            row++;
        }

        CreateTable(worksheet, row - 1, headers.Length, "TablaStock");

        worksheet.Cell(row, 8).Value = "Total";
        worksheet.Cell(row, 9).Value = items.Sum(item => item.StockValue);
        StyleTotalRow(worksheet, row, 8, 9);

        worksheet.Range(4, 5, row, 7).Style.NumberFormat.Format = QuantityFormat;
        worksheet.Range(4, 8, row - 1, 8).Style.NumberFormat.Format = CostFormat;
        worksheet.Range(4, 9, row, 9).Style.NumberFormat.Format = MoneyFormat;
        worksheet.Columns().AdjustToContents();

        var summarySheet = workbook.Worksheets.Add("Resumen");
        WriteTitle(summarySheet, "Resumen del almacén", subtitle, 2);
        var summaryRows = new (string Label, decimal Value)[]
        {
            ("Productos", summary.ProductCount),
            ("Unidades", summary.TotalUnits),
            ("Valor del inventario", summary.TotalValue),
            ("Bajo mínimo", summary.LowCount),
            ("Sin stock", summary.OutCount)
        };

        for (var index = 0; index < summaryRows.Length; index++)
        {
            summarySheet.Cell(index + 3, 1).Value = summaryRows[index].Label;
            summarySheet.Cell(index + 3, 2).Value = summaryRows[index].Value;
            summarySheet.Cell(index + 3, 1).Style.Font.Bold = true;
        }

        summarySheet.Cell(5, 2).Style.NumberFormat.Format = MoneyFormat;
        summarySheet.Columns().AdjustToContents();

        return ToBytes(workbook);
    }

    public byte[] BuildKardexReport(string subtitle, IReadOnlyList<MovementDto> movements)
    {
        using var workbook = new XLWorkbook();
        var worksheet = workbook.Worksheets.Add("Kardex");

        var headers = new[]
        {
            "Fecha", "SKU", "Producto", "Almacén", "Movimiento", "Documento",
            "Entrada", "Salida", "Saldo", "Costo unit.", "Costo prom.", "Usuario", "Notas"
        };
        WriteTitle(worksheet, "Kardex de inventario", subtitle, headers.Length);
        WriteHeaders(worksheet, headers);

        var row = 4;
        foreach (var movement in movements.OrderBy(item => item.CreatedAt))
        {
            worksheet.Cell(row, 1).Value = BusinessTime.ToLima(movement.CreatedAt);
            worksheet.Cell(row, 2).Value = movement.Sku;
            worksheet.Cell(row, 3).Value = movement.ProductName;
            worksheet.Cell(row, 4).Value = movement.WarehouseCode;
            worksheet.Cell(row, 5).Value = movement.MovementTypeName;
            worksheet.Cell(row, 6).Value = movement.ReferenceCode ?? string.Empty;
            worksheet.Cell(row, 7).Value = movement.Direction > 0 ? movement.Quantity : Blank.Value;
            worksheet.Cell(row, 8).Value = movement.Direction < 0 ? movement.Quantity : Blank.Value;
            worksheet.Cell(row, 9).Value = movement.BalanceAfter;
            worksheet.Cell(row, 10).Value = movement.UnitCost;
            worksheet.Cell(row, 11).Value = movement.AverageCostAfter;
            worksheet.Cell(row, 12).Value = movement.CreatedByName;
            worksheet.Cell(row, 13).Value = movement.Notes ?? string.Empty;
            row++;
        }

        CreateTable(worksheet, row - 1, headers.Length, "TablaKardex");

        var lastDataRow = Math.Max(row - 1, 4);
        worksheet.Range(4, 1, lastDataRow, 1).Style.NumberFormat.Format = DateTimeFormat;
        worksheet.Range(4, 7, lastDataRow, 9).Style.NumberFormat.Format = QuantityFormat;
        worksheet.Range(4, 10, lastDataRow, 11).Style.NumberFormat.Format = CostFormat;
        worksheet.Columns().AdjustToContents();

        return ToBytes(workbook);
    }

    public byte[] BuildProductImportTemplate(ProductImportCatalogs catalogs)
    {
        using var workbook = new XLWorkbook();

        var products = workbook.Worksheets.Add("Productos");
        var headers = ProductImportColumns.All;
        for (var column = 0; column < headers.Length; column++)
        {
            var cell = products.Cell(1, column + 1);
            cell.Value = headers[column];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = ProductImportColumns.Required.Contains(headers[column]) ? XLColor.FromHtml("#CCFBF1") : XLColor.FromHtml("#F1F5F9");
        }

        var example = new[]
        {
            "LEC-GLO-400", "Leche Gloria tarro 400 g", catalogs.Categories.FirstOrDefault() ?? "Abarrotes",
            catalogs.Units.Any(unit => unit.Code == "NIU") ? "NIU" : catalogs.Units.FirstOrDefault().Code ?? "NIU", "4.50", string.Empty, "7751271000123", "12", string.Empty, "24", "3.80", "sí",
            "Fila de ejemplo: reemplázala o bórrala"
        };
        for (var column = 0; column < example.Length; column++)
        {
            products.Cell(2, column + 1).Value = example[column];
        }

        products.Range(2, 1, 2, headers.Length).Style.Font.FontColor = XLColor.Gray;
        products.Column(1).Style.NumberFormat.Format = "@";
        products.Column(7).Style.NumberFormat.Format = "@";
        products.SheetView.FreezeRows(1);
        products.Columns().AdjustToContents();

        var lists = workbook.Worksheets.Add("Valores válidos");
        lists.Cell(1, 1).Value = "categoria";
        lists.Cell(1, 2).Value = "marca";
        lists.Cell(1, 3).Value = "unidad (código)";
        lists.Cell(1, 4).Value = "unidad (nombre)";
        lists.Row(1).Style.Font.Bold = true;
        for (var i = 0; i < catalogs.Categories.Count; i++)
        {
            lists.Cell(i + 2, 1).Value = catalogs.Categories[i];
        }

        for (var i = 0; i < catalogs.Brands.Count; i++)
        {
            lists.Cell(i + 2, 2).Value = catalogs.Brands[i];
        }

        for (var i = 0; i < catalogs.Units.Count; i++)
        {
            lists.Cell(i + 2, 3).Value = catalogs.Units[i].Code;
            lists.Cell(i + 2, 4).Value = catalogs.Units[i].Name;
        }

        lists.Columns().AdjustToContents();

        var help = workbook.Worksheets.Add("Instrucciones");
        var notes = new[]
        {
            "Cómo importar productos en Magazing",
            "1. Llena la hoja \"Productos\" desde la fila 2 (una fila por producto). No cambies los encabezados.",
            "2. Obligatorias (en verde): sku, nombre, categoria, unidad, precio.",
            "3. categoria, marca y unidad deben existir: revisa la hoja \"Valores válidos\". La unidad puede ser el código (NIU) o el nombre.",
            "4. precio es el precio de venta con IGV. Usa punto o coma decimal (4.50 o 4,50).",
            "5. afecto_igv: sí o no (vacío = sí). stock_minimo vacío = 0.",
            "6. stock_inicial (opcional): unidades que ya tienes. Entran al almacén que elijas al importar, como saldo inicial en el kardex.",
            "7. costo: costo unitario de compra. Es obligatorio si pones stock_inicial y define el costo promedio del producto.",
            "8. Si dejas stock_inicial vacío, el producto se crea con stock 0.",
            "9. Al subir el archivo verás una vista previa: solo se crean las filas sin errores."
        };
        for (var i = 0; i < notes.Length; i++)
        {
            help.Cell(i + 1, 1).Value = notes[i];
        }

        help.Cell(1, 1).Style.Font.Bold = true;
        help.Cell(1, 1).Style.Font.FontSize = 13;
        help.Column(1).Width = 110;

        return ToBytes(workbook);
    }

    private static decimal Margin(decimal grossProfit, decimal subtotal)
    {
        return subtotal == 0 ? 0 : Math.Round(grossProfit / subtotal * 100, 2);
    }

    private static string StatusLabel(string status)
    {
        return status switch
        {
            StockStatus.Out => "Sin stock",
            StockStatus.Low => "Bajo mínimo",
            _ => "Normal"
        };
    }

    private static void WriteTitle(IXLWorksheet worksheet, string title, string subtitle, int columns)
    {
        var titleRange = worksheet.Range(1, 1, 1, columns);
        titleRange.Merge();
        titleRange.Value = $"Magazing · {title}";
        titleRange.Style.Font.Bold = true;
        titleRange.Style.Font.FontSize = 14;
        titleRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

        var subtitleRange = worksheet.Range(2, 1, 2, columns);
        subtitleRange.Merge();
        subtitleRange.Value = $"{subtitle} · generado el {BusinessTime.ToLima(DateTime.UtcNow):dd/MM/yyyy HH:mm}";
        subtitleRange.Style.Font.Italic = true;
        subtitleRange.Style.Font.FontColor = XLColor.Gray;
        subtitleRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
    }

    private static void WriteHeaders(IXLWorksheet worksheet, string[] headers)
    {
        for (var column = 0; column < headers.Length; column++)
        {
            worksheet.Cell(3, column + 1).Value = headers[column];
        }
    }

    private static void CreateTable(IXLWorksheet worksheet, int lastRow, int columns, string tableName)
    {
        var range = worksheet.Range(3, 1, Math.Max(lastRow, 4), columns);
        var table = range.CreateTable(tableName);
        table.Theme = XLTableTheme.TableStyleMedium2;
    }

    private static void StyleTotalRow(IXLWorksheet worksheet, int row, int firstColumn, int lastColumn)
    {
        var totalRange = worksheet.Range(row, firstColumn, row, lastColumn);
        totalRange.Style.Font.Bold = true;
        totalRange.Style.Fill.BackgroundColor = XLColor.LightGray;
    }

    private static byte[] ToBytes(XLWorkbook workbook)
    {
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }
}
