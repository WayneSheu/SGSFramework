using SGSFramework.Core.Abstractions.Identities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SGSFramework.AuthTokenBucket.Abstractions;
using SGSFramework.Core.Abstractions.Adapters;
using SGSFramework.Core.Abstractions.Entities.Base;
using SGSFramework.Core.Abstractions.Entities.Identities;
using SGSFramework.Core.Abstractions.Transactions;
using SGSFramework.Identity.Abstractions;
using SGSFramework.Identity.Abstractions.Strategies;
using SGSFramework.Identity.Repositories;
using SGSFramework.Identity.Services;
using SGSFramework.Identity.Strategies;
using SGSFramework.Identity.Transactions;

namespace SGSFramework.Identity.Extensions
{
    /// <summary>
    /// 提供泛型化 Identity 套件的注入擴充方法
    /// </summary>
    public static class DependencyInjection
    {
        /// <summary>
        /// 註冊擴充的泛型 Identity 套件服務
        /// </summary>
        public static IServiceCollection AddGenericIdentityPackage<TContext, TUser, TRole, TKey>(
           this IServiceCollection services,
           Action<IdentityOptions>? setupAction = null)
           where TContext : DbContext
           where TUser : IdentityUser<TKey>, IBaseUser, new()
           where TRole : IdentityRole<TKey>, IRoleEntity, new() // <--  IRoleEntity 約束
           where TKey : IEquatable<TKey>
        {
            
            // 1. 確保註冊 HttpContextAccessor (SignInManager 必備依賴)
            services.AddHttpContextAccessor();

            // 2. 使用傳入的泛型 TUser 初始化 Identity 核心，並鏈結正確的 TRole
            services.AddIdentityCore<TUser>(setupAction ?? (options =>
            {
                // 預設安全設定
                options.Password.RequireDigit = true;
                options.Password.RequiredLength = 8;
                options.User.RequireUniqueEmail = true;
            }))
            .AddRoles<TRole>() // 必須先指定 RoleType
            .AddSignInManager<SignInManager<TUser>>()
            .AddUserManager<UserManager<TUser>>()
            .AddRoleManager<RoleManager<TRole>>() // 正確注入 RoleManager<TRole>
            .AddEntityFrameworkStores<TContext>()
            .AddDefaultTokenProviders();

            // 3. 註冊泛型倉儲服務
            services.AddScoped<IGenericIdentityRepository<TUser, TKey>, GenericIdentityRepository<TContext, TUser, TRole, TKey>>();
            // 註冊 UserLabRepository 介面與實作對應
            services.AddScoped<IUserLabRepository, UserLabRepository>();

            // 4. 註冊角色與使用者管理服務 (同時支援開放泛型與具體對應)
            services.AddScoped(typeof(IRoleManagementService<,>), typeof(RoleManagementService<,>));
            services.AddScoped<IRoleManagementService<TRole, TKey>, RoleManagementService<TRole, TKey>>();
            // 實驗室專屬角色的適用實驗室維護：供 ORG 外掛模組的控制器注入（契約位於 AuthTokenBucket）
            services.AddScoped<SGSFramework.AuthTokenBucket.Services.IRoleLabScopeService>(sp => sp.GetRequiredService<IRoleManagementService<TRole, TKey>>());

            // 過渡期角色：期限管理與到期自動回收排程
            services.AddScoped<IRoleExpirationService, RoleExpirationService>();
            services.AddHostedService<RoleExpirationWorker>();

            // 定期權限覆核
            services.AddScoped<IAccessReviewService, AccessReviewService>();
            services.AddScoped<SGSFramework.AuthTokenBucket.Services.ILabDirectoryService, LabDirectoryService>();
            // 使用者維護範圍（由 RUL Row 規則決定可見成員）
            services.AddScoped<IUserMemberScope, UserMemberScopeService>();

            // 支援泛型與具體 UserManagementService 註冊
            services.AddScoped(typeof(IUserManagementService<,,>), typeof(UserManagementService<,,>));
            services.AddScoped<IUserManagementService, UserManagementService>();


            // 註冊抽象化 UnitOfWork
            services.AddScoped<IUnitOfWork, UnitOfWork>();
            // 註冊所有具體的策略實作
            services.AddScoped<IUserProvisioningStrategy, AtomicUserProvisioningStrategy<TUser, TRole, TKey>>();
            services.AddScoped<IUserProvisioningStrategy, EventDrivenUserProvisioningStrategy<TUser, TRole, TKey>>();
            // 註冊工廠，利用 DI 自動收集所有實作項目
            services.AddScoped<IUserProvisioningStrategyFactory, UserProvisioningStrategyFactory>();
            return services;
        }
    }
}