using Abp.AspNetCore;
using Abp.AspNetCore.Configuration;
using Abp.AspNetCore.Mvc.ExceptionHandling;
using Castle.MicroKernel.Registration;
using TOEIC.ExceptionHandling;
using Abp.AspNetCore.SignalR;
using Abp.Modules;
using Abp.Reflection.Extensions;
using Abp.Zero.Configuration;
using TOEIC.Authentication.JwtBearer;
using TOEIC.Configuration;
using TOEIC.EntityFrameworkCore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using System;
using System.Text;

namespace TOEIC
{
    [DependsOn(
         typeof(TOEICApplicationModule),
         typeof(TOEICEntityFrameworkModule),
         typeof(AbpAspNetCoreModule)
        , typeof(AbpAspNetCoreSignalRModule)
     )]
    public class TOEICWebCoreModule : AbpModule
    {
        private readonly IWebHostEnvironment _env;
        private readonly IConfigurationRoot _appConfiguration;

        public TOEICWebCoreModule(IWebHostEnvironment env)
        {
            _env = env;
            _appConfiguration = env.GetAppConfiguration();
        }

        public override void PreInitialize()
        {
            // MVC lấy filter từ DI theo kiểu AbpExceptionFilter (options.Filters.AddService): đặt bản của mình làm mặc định
            IocManager.IocContainer.Register(
                Component.For<AbpExceptionFilter>().ImplementedBy<TOEICExceptionFilter>()
                    .Named("TOEICExceptionFilterAsAbpExceptionFilter").LifestyleTransient().IsDefault());

            Configuration.DefaultNameOrConnectionString = _appConfiguration.GetConnectionString(
                TOEICConsts.ConnectionStringName
            );

            // Use database for language management
            Configuration.Modules.Zero().LanguageManagement.EnableDbLocalization();

            Configuration.Modules.AbpAspNetCore()
                 .CreateControllersForAppServices(
                     typeof(TOEICApplicationModule).GetAssembly()
                 );

            ConfigureTokenAuth();
        }

        private void ConfigureTokenAuth()
        {
            IocManager.Register<TokenAuthConfiguration>();
            var tokenAuthConfig = IocManager.Resolve<TokenAuthConfiguration>();

            // Từ chối khởi động nếu SecurityKey còn là placeholder trong appsettings.json
            var securityKey = TOEICConsts.RequireSecret(_appConfiguration["Authentication:JwtBearer:SecurityKey"], "Authentication:JwtBearer:SecurityKey");
            tokenAuthConfig.SecurityKey = new SymmetricSecurityKey(Encoding.ASCII.GetBytes(securityKey));
            tokenAuthConfig.Issuer = _appConfiguration["Authentication:JwtBearer:Issuer"];
            tokenAuthConfig.Audience = _appConfiguration["Authentication:JwtBearer:Audience"];
            tokenAuthConfig.SigningCredentials = new SigningCredentials(tokenAuthConfig.SecurityKey, SecurityAlgorithms.HmacSha256);
            tokenAuthConfig.Expiration = TimeSpan.FromDays(1);
        }

        public override void Initialize()
        {
            IocManager.RegisterAssemblyByConvention(typeof(TOEICWebCoreModule).GetAssembly());
        }

        public override void PostInitialize()
        {
            IocManager.Resolve<ApplicationPartManager>()
                .AddApplicationPartsIfNotAddedBefore(typeof(TOEICWebCoreModule).Assembly);
        }
    }
}
