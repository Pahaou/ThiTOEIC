using TOEIC.Models.TokenAuth;
using TOEIC.Web.Controllers;
using Shouldly;
using System.Threading.Tasks;
using System.Net;
using Xunit;

namespace TOEIC.Web.Tests.Controllers;

public class HomeController_Tests : TOEICWebTestBase
{
    [Fact]
    public async Task Index_Test()
    {
        await AuthenticateAsync(null, new AuthenticateModel
        {
            UserNameOrEmailAddress = "admin",
            Password = "123qwe"
        });

        //Act
        var response = await GetResponseAsync(
            GetUrl<HomeController>(nameof(HomeController.Index)),
            HttpStatusCode.Found
        );

        response.Headers.Location!.ToString().ShouldContain("Exams");
    }
}
