using Abp.Application.Navigation;
using Abp.Authorization;
using Abp.Localization;
using TOEIC.Authorization;

namespace TOEIC.Web.Startup;

/// <summary>
/// This class defines menus for the application.
/// </summary>
public class TOEICNavigationProvider : NavigationProvider
{
    public override void SetNavigation(INavigationProviderContext context)
    {
        context.Manager.MainMenu
            .AddItem(
                new MenuItemDefinition(
                    PageNames.About,
                    L("About"),
                    url: "About",
                    icon: "fas fa-info-circle"
                )
            )
            .AddItem(
                new MenuItemDefinition(
                    PageNames.Home,
                    L("HomePage"),
                    url: "",
                    icon: "fas fa-home",
                    requiresAuthentication: true
                )
            ).AddItem(
                new MenuItemDefinition(
                    PageNames.Tenants,
                    L("Tenants"),
                    url: "Tenants",
                    icon: "fas fa-building",
                    permissionDependency: new SimplePermissionDependency(PermissionNames.Pages_Tenants)
                )
            );
    }

    private static ILocalizableString L(string name)
    {
        return new LocalizableString(name, TOEICConsts.LocalizationSourceName);
    }
}
