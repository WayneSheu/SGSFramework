using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;

namespace SGS.Modules.XXX1.Application.Extensions
{
    public static class ServiceCollectionExtensions
    {
        /// <summary>註冊 XXX1 模組 Application 層：掃描本組件內所有 MediatR Handler。</summary>
        public static IServiceCollection AddModuleXxx1Application(this IServiceCollection services, IConfiguration configuration)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(configuration);

            try
            {
                services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(Assembly.GetExecutingAssembly()));
                return services;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("[XXX1.Application] 依賴服務註冊失敗", ex);
            }
        }
    }
}
