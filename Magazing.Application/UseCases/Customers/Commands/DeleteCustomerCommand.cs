using Magazing.Domain.Entities;
using Magazing.Domain.Repositories;
using Magazing.Domain.Services.Sales;
using MediatR;

namespace Magazing.Application.UseCases.Customers.Commands;

public record DeleteCustomerCommand(Guid CustomerId) : IRequest;

internal sealed class DeleteCustomerCommandHandler(IUnitOfWork unitOfWork)
    : IRequestHandler<DeleteCustomerCommand>
{
    public async Task Handle(DeleteCustomerCommand request, CancellationToken cancellationToken)
    {
        var customers = unitOfWork.Repository<Customer>();
        var customer = await customers.GetByIdAsync(request.CustomerId, cancellationToken)
            ?? throw new KeyNotFoundException("El cliente no existe.");

        if (SalesRules.IsGenericCustomer(customer.DocumentType, customer.DocumentNumber))
        {
            throw new InvalidOperationException("El cliente CLIENTES VARIOS no se puede eliminar.");
        }

        if (await unitOfWork.Repository<Sale>().AnyAsync(item => item.CustomerId == request.CustomerId, cancellationToken))
        {
            throw new InvalidOperationException("El cliente tiene ventas registradas: desactívalo en lugar de eliminarlo.");
        }

        customers.Delete(customer);
        await unitOfWork.CompleteAsync(cancellationToken);
    }
}
