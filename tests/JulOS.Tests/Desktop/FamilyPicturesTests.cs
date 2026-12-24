using JulOS.Desktop;
using Xunit;

namespace JulOS.Tests.Desktop;

public class FamilyPicturesTests
{
    [Fact]
    public void A_family_app_gets_its_3d_picture_by_store_id_or_address_and_an_unknown_app_none()
    {
        Assert.Equal("/base/app-icons/to-do.svg", FamilyPictures.For("todo", null));
        Assert.Equal("/base/app-icons/nas.svg", FamilyPictures.For(null, "https://nas.example.com"));
        Assert.Equal("/base/app-icons/finance.svg", FamilyPictures.For(null, "https://web.example.com"));
        Assert.Equal("/base/app-icons/school.svg", FamilyPictures.For(null, "https://school-notes.example.com/"));
        Assert.Equal("/base/app-icons/hosts.svg", FamilyPictures.For("rechner", null));
        Assert.Equal("/base/app-icons/hosts.svg", FamilyPictures.For("machines", "https://m.example.com"));
        Assert.Equal("/base/app-icons/docker.svg", FamilyPictures.For("docker-app", null));
        Assert.Null(FamilyPictures.For("home-assistant", "https://ha.example.com"));
        Assert.Null(FamilyPictures.For(null, "not an address"));
    }
}
