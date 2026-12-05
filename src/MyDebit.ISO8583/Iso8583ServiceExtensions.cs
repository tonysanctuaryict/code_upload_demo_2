using Microsoft.Extensions.DependencyInjection;
using MyDebit.ISO8583.Services;

namespace MyDebit.ISO8583;

public static class Iso8583ServiceExtensions
{
    public static IServiceCollection AddIso8583Services(this IServiceCollection services)
    {
        services.AddSingleton<IIsoService, IsoService>();
        return services;
    }
}
