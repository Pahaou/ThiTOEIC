using System.Net;
using Abp.AspNetCore.Configuration;
using Abp.AspNetCore.Mvc.ExceptionHandling;
using Abp.UI;
using Abp.Web.Configuration;
using Abp.Web.Models;
using Microsoft.AspNetCore.Mvc.Filters;

namespace TOEIC.ExceptionHandling
{
    /// <summary>
    /// Lỗi nghiệp vụ (UserFriendlyException) trả 400 thay vì 500; error.message giữ nguyên.
    /// ABP v10.2 không có cấu hình cho việc này: AbpExceptionFilter.GetStatusCode (protected virtual) chỉ xử lý
    /// AbpAuthorization (401/403), AbpValidation (400), EntityNotFound (404), còn lại 500 khi bọc lỗi.
    /// Đăng ký thay AbpExceptionFilter trong TOEICWebCoreModule.
    /// </summary>
    public class TOEICExceptionFilter : AbpExceptionFilter
    {
        public TOEICExceptionFilter(
            IErrorInfoBuilder errorInfoBuilder,
            IAbpAspNetCoreConfiguration configuration,
            IAbpWebCommonModuleConfiguration abpWebCommonModuleConfiguration)
            : base(errorInfoBuilder, configuration, abpWebCommonModuleConfiguration)
        {
        }

        protected override int GetStatusCode(ExceptionContext context, bool wrapOnError) =>
            context.Exception is UserFriendlyException
                ? (int)HttpStatusCode.BadRequest
                : base.GetStatusCode(context, wrapOnError);
    }
}
