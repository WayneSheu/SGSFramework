using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SGS.Modules.Example.Application.Auditing;
using System.Reflection;

namespace SGS.Modules.Example.Application.Extensions
{
    public static class ServiceCollectionExtensions
    {
        /// <summary>註冊 Example 模組 Application 層：掃描本組件內所有 MediatR Handler。</summary>
        public static IServiceCollection AddModuleExampleApplication(this IServiceCollection services, IConfiguration configuration)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(configuration);

            try
            {
                services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(Assembly.GetExecutingAssembly()));
                services.AddHttpContextAccessor();
                services.AddScoped<ISampleOperationAuditor, SampleOperationAuditor>();
                return services;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("[Example.Application] 依賴服務註冊失敗", ex);
            }
        }
    }
}
