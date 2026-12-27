using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private CancellationTokenSource? avatarRequest;
    private bool avatarChecked;

    private Grid AccountPortrait(Session user)
    {
        var photo = new PersonPicture { Width=84, Height=84, DisplayName=user.Current?.Nickname ?? "" };
        var frame = new Image
        {
            IsHitTestVisible=false, RenderTransformOrigin=new Windows.Foundation.Point(.5,.5),
            RenderTransform=new ScaleTransform { ScaleX=1.32, ScaleY=1.32 }
        };
        photo.SetBinding(PersonPicture.ProfilePictureProperty,new Binding
        {
            Source=AccountAvatar, Path=new PropertyPath(nameof(PersonPicture.ProfilePicture))
        });
        frame.SetBinding(Image.SourceProperty,new Binding
        {
            Source=AccountPendant, Path=new PropertyPath(nameof(Image.Source))
        });
        return new Grid { Width=84, Height=84, Children={photo,frame} };
    }

    private static async Task<BitmapImage> DecodePortrait(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes,false).AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        if (decoder.PixelWidth is 0 or >4096 || decoder.PixelHeight is 0 or >4096)
            throw new InvalidDataException();
        stream.Seek(0);
        var image = new BitmapImage { DecodePixelWidth=240 };
        await image.SetSourceAsync(stream);
        if (image.PixelWidth==0 || image.PixelHeight==0) throw new InvalidDataException();
        return image;
    }

    private void SelectPortrait(bool sync)
    {
        avatarRequest?.Cancel();
        AccountAvatar.ProfilePicture=null;
        AccountPendant.Source=null;
        avatarChecked=false;
        if (session!=null) _=RefreshPortraitAsync(sync,loadCache:true);
    }

    private void SetPendant(bool enabled)
    {
        profile.ShowAvatarPendant=enabled;
        if (!enabled) AccountPendant.Source=null;
        else if (session!=null) _=RefreshPortraitAsync(true,loadCache:true);
    }

    private async Task RefreshPortraitAsync(bool sync, bool loadCache=false, bool manual=false)
    {
        if (session is not { } user || IsExiting) return;
        avatarRequest?.Cancel();
        using var request = avatarRequest = new CancellationTokenSource();
        var token=request.Token;
        bool Active() => !token.IsCancellationRequested && IsActiveLogin(user) && !IsExiting;

        async Task ShowPortrait(CommunityAvatar data, bool save)
        {
            var photo=await DecodePortrait(data.Photo);
            BitmapImage? pendant=null;
            if (data.Pendant!=null && profile.ShowAvatarPendant)
            {
                try { pendant=await DecodePortrait(data.Pendant); }
                catch { data=data with { Pendant=null }; }
            }
            if (!Active()) return;
            AccountAvatar.ProfilePicture=photo;
            AccountPendant.Source=profile.ShowAvatarPendant ? pendant : null;
            if (save) data.Save(user);
        }

        try
        {
            if (sync) avatarChecked=true;
            if (loadCache)
            {
                try
                {
                    if (CommunityAvatar.Load(user) is { } cached) await ShowPortrait(cached,false);
                }
                catch { /* A damaged local image must not prevent login or the next sync. */ }
            }
            if (!sync || !Active()) return;
            var avatar=await WithRenewal(user,s=>Community.GetAvatarAsync(s,profile.ShowAvatarPendant,token));
            if (Active()) await ShowPortrait(avatar,true);
            if (manual && Active()) ShowNotice("Avatar_Updated".GetLocalized(),InfoBarSeverity.Success);
        }
        catch (Exception)
        {
            if (manual && Active()) ShowNotice("Avatar_SyncFailed".GetLocalized(),InfoBarSeverity.Error);
        }
        finally
        {
            if (avatarRequest==request) avatarRequest=null;
        }
    }
}
