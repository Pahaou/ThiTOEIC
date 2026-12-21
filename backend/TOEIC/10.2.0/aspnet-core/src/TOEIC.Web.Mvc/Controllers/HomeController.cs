using Abp.AspNetCore.Mvc.Authorization;
using TOEIC.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace TOEIC.Web.Controllers;

[AbpMvcAuthorize]
public class HomeController : TOEICControllerBase
{
    // Cổng giảng viên bắt đầu ở danh sách đề (Stitch); dashboard mẫu của template không dùng
    public ActionResult Index()
    {
        return RedirectToAction("Index", "Exams");
    }
}
