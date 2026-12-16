using Base.Core;
using Base.Service;
using Base.Web;
using JulOS.Hub;

namespace JulOS.Setup;

/// <summary>
/// The steps the owner is guided through after the first account (decision 135): the address, the apps, the backup, the family. They are the base's guided setup (<see cref="BaseAppOptions.Setup"/>, base decisions 796 to 798), not a wizard of JulOS's own:
/// the frame at <c>/setup/steps</c> leads, the pages of <c>Pages/Start</c> do the work, and the end page is the base's. Each step is for the owner of the centre alone (<see cref="SetupScope.Person"/> with the permission of the centre, and <c>Applies</c> asks
/// whether the viewer IS the owner, so another administrator never sees them), has a live <c>Done</c> check through <see cref="ReadSetupProgress"/> and says <c>HasForm</c>: the page's own button is the one that leads on. The backup and the family may be put off; the apps may too, so a server
/// whose docker app is not there is never stuck.
/// </summary>
public static class SetupSteps
{
    public const string Address = "address", Apps = "apps", Backup = "backup", Family = "family";

    /// <summary>The page of a step (without the <c>?setup=</c> the frame adds).</summary>
    public static string PathOf(string key) => "/start/" + key;

    private static async ValueTask<SetupProgress?> ProgressAsync(SetupCall call)
    {
        var result = await call.Run(call.Service<ReadSetupProgress>(), default);
        return result.Ok ? result.Value : null;
    }

    private static Base.Web.SetupStep Step(string key, Localized title, Localized text, bool maySkip, Func<SetupProgress, bool> done) =>
        new(key, title, text, PathOf(key), maySkip, async call => await ProgressAsync(call) is { } p && done(p))
        {
            Scope = SetupScope.Person,
            Permission = HubPermissions.Centre,
            Applies = async call => await ProgressAsync(call) is { BeforeGuided: false },          // the owner alone (for anybody else the service says "owner only"), and never on an install older than the guided setup (decision 136)
            HasForm = true,
        };

    public static readonly IReadOnlyList<Base.Web.SetupStep> All =
    [
        Step(Address, new("Your address", "Deine Adresse"), new("How you reach JulOS: only at home, or with a domain of your own.", "Wie du JulOS erreichst: nur zu Hause oder mit einer eigenen Domain."), false, p => p.Address),
        Step(Apps, new("Apps", "Apps"), new("Choose the apps from the store to install now.", "Wähle die Apps aus dem Store, die jetzt installiert werden sollen."), true, p => p.Apps),
        Step(Backup, new("Backup", "Sicherung"), new("A folder for a second copy and the recovery key, optional.", "Ein Ordner für eine zweite Kopie und der Wiederherstellungsschlüssel, freiwillig."), true, p => p.Backup),
        Step(Family, new("Invite your family", "Familie einladen"), new("Invite a first person with a link, optional.", "Lade eine erste Person mit einem Link ein, freiwillig."), true, p => p.Family),
    ];
}
