namespace StreamHub.Mobile;

public sealed partial class Main
{
    private bool selectingPhoto;
    private string? photoStatus;
    private IProfilePhotoPicker? PhotoPicker => Services.GetService(typeof(IProfilePhotoPicker)) as IProfilePhotoPicker;

    private async Task ChangePhotoAsync()
    {
        if (selectingPhoto || PhotoPicker is not { } picker) return;
        selectingPhoto = true;
        photoStatus = null;
        var profile = State.Profile.Id;
        try
        {
            if (await picker.PickAsync() is { } photo)
            {
                await State.SetProfilePhotoAsync(profile, photo);
                if (State.Profile.Id == profile) photoStatus = "Foto actualizada.";
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            photoStatus = "No se pudo guardar esa foto. Elige otra imagen e inténtalo de nuevo.";
        }
        finally { selectingPhoto = false; }
    }

    private async Task RemovePhotoAsync()
    {
        await State.SetProfilePhotoAsync(State.Profile.Id, null);
        photoStatus = "Foto eliminada.";
    }
}
