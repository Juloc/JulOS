namespace JulOS.Hub;

/// <summary>The permissions of the administration of the sign-in centre (SEC-03). Only the role <c>admin</c> holds them (it holds every permission); on top of that the pages and services of the centre are for the pinned owner alone (<see cref="IssuerOwner"/>, decision 18).</summary>
public static class HubPermissions
{
    public const string Centre = "julos.centre";
}
