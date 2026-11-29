using Magazing.Application.DTOs.Catalog;
using Magazing.Application.Services;
using Magazing.Domain.Entities;
using Magazing.Domain.Repositories;
using Magazing.Domain.Services.Inventory;
using MediatR;
using Unit = Magazing.Domain.Entities.Unit;

namespace Magazing.Application.UseCases.Products.Commands;

public record ImportProductsCommand(
    Stream Content,
    string FileName,
    bool DryRun,
    Guid? WarehouseId,
    bool CanAdjustStock,
    Guid CreatedBy) : IRequest<ProductImportResultDto>;

internal sealed class ImportProductsCommandHandler(IUnitOfWork unitOfWork, ISpreadsheetReader spreadsheetReader, InventoryLedger inventoryLedger)
    : IRequestHandler<ImportProductsCommand, ProductImportResultDto>
{
    public async Task<ProductImportResultDto> Handle(ImportProductsCommand request, CancellationToken cancellationToken)
    {
        var rows = spreadsheetReader.Read(request.Content, request.FileName);
        if (rows.Count == 0)
        {
            throw new InvalidOperationException("El archivo no tiene productos: llena la plantilla desde la fila 2.");
        }

        var missing = ProductImportColumns.Required.Where(column => !rows[0].Cells.ContainsKey(column)).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"Faltan columnas obligatorias: {string.Join(", ", missing)}. Usa la plantilla.");
        }

        if (request.WarehouseId is { } warehouseId)
        {
            var warehouse = await unitOfWork.Repository<Warehouse>().GetByIdAsync(warehouseId, cancellationToken)
                ?? throw new KeyNotFoundException("El almacén no existe.");

            if (!warehouse.IsActive)
            {
                throw new InvalidOperationException($"El almacén {warehouse.Code} está inactivo.");
            }
        }

        var categories = (await unitOfWork.Repository<Category>().FindAsync(item => item.IsActive, cancellationToken))
            .GroupBy(item => ImportText.Key(item.Name)).ToDictionary(group => group.Key, group => group.First().CategoryId);
        var brands = (await unitOfWork.Repository<Brand>().FindAsync(item => item.IsActive, cancellationToken))
            .GroupBy(item => ImportText.Key(item.Name)).ToDictionary(group => group.Key, group => group.First().BrandId);
        var units = (await unitOfWork.Repository<Unit>().FindAsync(item => true, cancellationToken)).ToList();
        var unitKeys = units.Select(item => (Key: ImportText.Key(item.Code), item.UnitId))
            .Concat(units.Select(item => (Key: ImportText.Key(item.Name), item.UnitId)))
            .GroupBy(item => item.Key).ToDictionary(group => group.Key, group => group.First().UnitId);
        var decimalUnits = units.Where(item => item.AllowsDecimals).Select(item => item.UnitId).ToHashSet();

        var skus = rows.Select(row => ProductFactory.NormalizeSku(Cell(row, ProductImportColumns.Sku))).Where(sku => sku.Length > 0).ToList();
        var barcodes = rows.Select(row => ProductFactory.NormalizeBarcode(Cell(row, ProductImportColumns.Barcode))).OfType<string>().ToList();
        var products = unitOfWork.Repository<Product>();
        var existingSkus = (await products.FindAsync(item => skus.Contains(item.Sku), cancellationToken)).Select(item => item.Sku).ToHashSet();
        var existingBarcodes = (await products.FindAsync(item => item.Barcode != null && barcodes.Contains(item.Barcode), cancellationToken))
            .Select(item => item.Barcode!).ToHashSet();

        var result = new ProductImportResultDto { DryRun = request.DryRun, TotalRows = rows.Count, WarehouseId = request.WarehouseId };
        var valid = new List<(ProductImportRowDto Row, ParsedRow Parsed)>();
        var seenSkus = new HashSet<string>();
        var seenBarcodes = new HashSet<string>();

        foreach (var row in rows)
        {
            var sku = ProductFactory.NormalizeSku(Cell(row, ProductImportColumns.Sku));
            var name = Cell(row, ProductImportColumns.Name);
            var line = new ProductImportRowDto
            {
                Row = row.Number,
                Sku = sku,
                Name = name,
                InitialStock = TryDecimal(Cell(row, ProductImportColumns.InitialStock)),
                Cost = TryDecimal(Cell(row, ProductImportColumns.Cost))
            };
            result.Rows.Add(line);

            try
            {
                var parsed = ParseRow(row, sku, name, categories, brands, unitKeys, decimalUnits);
                var product = parsed.Product;
                line.InitialStock = parsed.InitialStock;
                line.Cost = parsed.Cost;

                if (parsed.InitialStock is > 0)
                {
                    if (!request.CanAdjustStock)
                    {
                        throw new InvalidOperationException("No tienes permiso para registrar stock: deja stock_inicial vacío o pide el permiso de ajustes de inventario.");
                    }

                    if (request.WarehouseId is null)
                    {
                        throw new InvalidOperationException("Elige el almacén donde entra el stock inicial.");
                    }
                }

                if (existingSkus.Contains(sku))
                {
                    throw new InvalidOperationException("Ya existe un producto con ese SKU.");
                }

                if (!seenSkus.Add(sku))
                {
                    throw new InvalidOperationException("El SKU se repite en el archivo.");
                }

                if (product.Barcode is { } barcode && (existingBarcodes.Contains(barcode) || !seenBarcodes.Add(barcode)))
                {
                    throw new InvalidOperationException("El código de barras ya existe o se repite en el archivo.");
                }

                valid.Add((line, parsed));
            }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException)
            {
                line.Status = ProductImportStatuses.Error;
                line.Message = ex.Message;
            }
        }

        result.ValidRows = valid.Count;
        result.ErrorRows = result.Rows.Count - valid.Count;
        result.WithStock = valid.Count(item => item.Parsed.InitialStock is > 0);

        if (request.DryRun || valid.Count == 0)
        {
            return result;
        }

        foreach (var (line, parsed) in valid)
        {
            var product = await ProductFactory.AddAsync(unitOfWork, parsed.Product, request.CreatedBy, cancellationToken);

            if (parsed.InitialStock is > 0 && request.WarehouseId is { } targetWarehouseId)
            {
                inventoryLedger.TrackNewProduct(product, decimalUnits.Contains(product.UnitId));
                await inventoryLedger.RegisterAsync(new InventoryMovementRequest(
                    product.ProductId,
                    targetWarehouseId,
                    MovementTypeCodes.Initial,
                    parsed.InitialStock.Value,
                    parsed.Cost,
                    ReferenceTypes.Initial,
                    null,
                    "Stock inicial (importación de productos)",
                    request.CreatedBy), cancellationToken);
            }
            else if (parsed.Cost is { } cost)
            {
                product.AverageCost = decimal.Round(cost, 4);
            }

            line.Status = ProductImportStatuses.Created;
        }

        await unitOfWork.CompleteAsync(cancellationToken);
        result.Created = valid.Count;

        return result;
    }

    private sealed record ParsedRow(NewProduct Product, decimal? InitialStock, decimal? Cost);

    private static ParsedRow ParseRow(
        SpreadsheetRow row,
        string sku,
        string name,
        IReadOnlyDictionary<string, Guid> categories,
        IReadOnlyDictionary<string, Guid> brands,
        IReadOnlyDictionary<string, Guid> units,
        IReadOnlySet<Guid> decimalUnits)
    {
        if (sku.Length == 0)
        {
            throw new InvalidOperationException("Falta el SKU.");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidOperationException("Falta el nombre.");
        }

        var categoryText = Cell(row, ProductImportColumns.Category);
        if (!categories.TryGetValue(ImportText.Key(categoryText), out var categoryId))
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(categoryText)
                ? "Falta la categoría."
                : $"La categoría \"{categoryText}\" no existe o está inactiva.");
        }

        var unitText = Cell(row, ProductImportColumns.Unit);
        if (!units.TryGetValue(ImportText.Key(unitText), out var unitId))
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(unitText)
                ? "Falta la unidad."
                : $"La unidad \"{unitText}\" no existe.");
        }

        Guid? brandId = null;
        var brandText = Cell(row, ProductImportColumns.Brand);
        if (!string.IsNullOrWhiteSpace(brandText))
        {
            brandId = brands.TryGetValue(ImportText.Key(brandText), out var id)
                ? id
                : throw new InvalidOperationException($"La marca \"{brandText}\" no existe. Créala primero o deja la celda vacía.");
        }

        var price = ImportText.ParseDecimal(Cell(row, ProductImportColumns.Price))
            ?? throw new InvalidOperationException("Falta el precio.");
        ProductReadModel.ValidatePrice(price);

        var minStock = ImportText.ParseDecimal(Cell(row, ProductImportColumns.MinStock)) ?? 0;
        var maxStock = ImportText.ParseDecimal(Cell(row, ProductImportColumns.MaxStock));
        if (minStock < 0)
        {
            throw new InvalidOperationException("El stock mínimo no puede ser negativo.");
        }

        if (maxStock is { } max && max < minStock)
        {
            throw new InvalidOperationException("El stock máximo no puede ser menor que el mínimo.");
        }

        var initialStock = ImportText.ParseDecimal(Cell(row, ProductImportColumns.InitialStock));
        var cost = ImportText.ParseDecimal(Cell(row, ProductImportColumns.Cost));

        if (initialStock < 0)
        {
            throw new InvalidOperationException("El stock inicial no puede ser negativo.");
        }

        if (initialStock is { } quantity && quantity != decimal.Truncate(quantity) && !decimalUnits.Contains(unitId))
        {
            throw new InvalidOperationException($"La unidad \"{unitText}\" no admite stock con decimales.");
        }

        if (cost < 0)
        {
            throw new InvalidOperationException("El costo no puede ser negativo.");
        }

        if (initialStock is > 0 && cost is null)
        {
            throw new InvalidOperationException("Indica el costo unitario del stock inicial.");
        }

        if (cost is { } unitCost && unitCost > price)
        {
            throw new InvalidOperationException("El costo es mayor que el precio de venta: revisa los valores.");
        }

        var product = new NewProduct(
            sku,
            ProductFactory.NormalizeBarcode(Cell(row, ProductImportColumns.Barcode)),
            name,
            Cell(row, ProductImportColumns.Description),
            categoryId,
            brandId,
            unitId,
            ImportText.ParseBool(Cell(row, ProductImportColumns.Taxable), true),
            minStock,
            maxStock,
            price,
            null);

        return new ParsedRow(product, initialStock is > 0 ? initialStock : null, cost);
    }

    private static decimal? TryDecimal(string value)
    {
        try
        {
            return ImportText.ParseDecimal(value);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string Cell(SpreadsheetRow row, string column)
    {
        return row.Cells.TryGetValue(column, out var value) ? value : string.Empty;
    }
}
