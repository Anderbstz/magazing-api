using Magazing.Application.DTOs.Sales;
using Magazing.Domain.Entities;
using Magazing.Domain.Repositories;
using MediatR;

namespace Magazing.Application.UseCases.Sales.Queries;

public record GetPosCategoriesQuery : IRequest<List<PosCategoryDto>>;

internal sealed class GetPosCategoriesQueryHandler(IUnitOfWork unitOfWork)
    : IRequestHandler<GetPosCategoriesQuery, List<PosCategoryDto>>
{
    public async Task<List<PosCategoryDto>> Handle(GetPosCategoriesQuery request, CancellationToken cancellationToken)
    {
        var counts = (await unitOfWork.Repository<Product>().FindAsync(item => item.IsActive, cancellationToken))
            .GroupBy(item => item.CategoryId)
            .ToDictionary(group => group.Key, group => group.Count());

        var categoryIds = counts.Keys.ToList();

        return (await unitOfWork.Repository<Category>()
                .FindAsync(item => item.IsActive && categoryIds.Contains(item.CategoryId), cancellationToken))
            .OrderBy(item => item.Name)
            .Select(item => new PosCategoryDto
            {
                CategoryId = item.CategoryId,
                Name = item.Name,
                ProductCount = counts[item.CategoryId]
            })
            .ToList();
    }
}
