namespace Magazing.Application.DTOs.Sales;

public class PosCategoryDto
{
    public Guid CategoryId { get; set; }

    public string Name { get; set; } = null!;

    public int ProductCount { get; set; }
}
