using MyDebit.Application.Commands;
using MyDebit.Application.Services;
using MyDebit.Domain.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace MyDebit.Application;

public static class ApplicationServiceExtensions
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        services.AddScoped<ICreatePurchaseHandler, CreatePurchaseHandler>();
        services.AddScoped<ICreateReversalHandler, CreateReversalHandler>();
        return services;
    }
}
