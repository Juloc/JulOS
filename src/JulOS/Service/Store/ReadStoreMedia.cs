using Base.Core;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>
/// One image of an app of the docker app's catalog (its icon or one of its screenshots) for JulOS's own route <c>/store/media/...</c>: JulOS fetches the docker app's door with its own key (<see cref="DockerSession.ImageAsync"/>, the address made here from the app's id, never taken from an entry), the body is checked
/// (at most 256 KB, png, webp or jpeg by its first bytes, never svg) and kept in a small memory cache (<see cref="StoreMediaCache"/>); the browser never loads a foreign address. Every failure is the same <see cref="StoreErrors.NotThere"/> (a missing image, a refused one, an unreachable docker app): nothing of the other server leaks.
/// The owner alone; one trip to the database.
/// </summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ReadStoreMedia(DockerAppClient docker, StoreMediaCache cache) : Service<MediaInput, MediaView>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override Error? Validate(MediaInput input) => StoreRules.AppOk(input.App) && (input.Shot is not { } n || StoreRules.ShotOk(n)) ? null : StoreErrors.NotThere;

    protected override async ValueTask<Result<MediaView>> Run(Call<MediaInput> c)
    {
        var (owner, config) = await StoreErrors.OwnerAndConfigAsync(c.Sql, c.UserId, c.Ct);
        if (!owner) return StoreErrors.NotThere;
        var key = StoreMediaCache.KeyOf(c.In.App, c.In.Shot);
        var held = cache.Get(key);
        try
        {
            var session = await docker.OpenAsync(config, c.Ct);
            var image = await session.ImageAsync(c.In.Shot is { } n ? StoreRules.ShotDoor(c.In.App, n) : StoreRules.IconDoor(c.In.App), held?.DockerETag, c.Ct);
            if (image is null) return held is { } kept ? kept.View : StoreErrors.NotThere;          // 304: the copy stands
            var view = new MediaView(image.Bytes, image.ContentType, StoreMediaCache.ETagOf(image.Bytes));
            cache.Put(key, image.ETag, view);
            return view;
        }
        catch (DockerAppException e)
        {
            if (e.Code == "not_found") cache.Drop(key);
            return StoreErrors.NotThere;
        }
    }
}
