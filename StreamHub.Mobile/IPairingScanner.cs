namespace StreamHub.Mobile;

public interface IPairingScanner
{
    Task<string?> ScanAsync();
}
