using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Files;
using JulOS.Hub;
using JulOS.Setup;

namespace JulOS.Start;

/// <summary>
/// "Load the certificate" of the step "address" (decision 135): the certificate of JulOS's own authority as a download, when the start package left it in the data folder (<see cref="ReadSetupAddress.CertificateFile"/>). A page that answers a file (the page's session and permission were checked
/// before <c>Load</c>): the owner alone; no file or one that is no certificate is "not found". Never a private key: the service refuses a file that holds one.
/// </summary>
[Page(Address, HubPermissions.Centre)]
public sealed class CertificatePage(ReadHomeCertificate read) : Page
{
    public const string Address = AddressPage.CertificateAddress;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        c.File(FileAnswer.Bytes(result.Value, "application/x-x509-ca-cert", "julos-ca.crt"));
    }

    public override void Define(PageBody page) { }
}
