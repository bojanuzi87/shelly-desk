using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;

namespace ShellyDesk;

internal sealed class DeskOperationException(string message, Exception? inner = null) : InvalidOperationException(message, inner);
internal sealed class DeskInputException(string message) : ArgumentException(message);
internal sealed class DialogCanceledException : Exception;

internal static class DeskErrors
{
    public static string Describe(Exception error) => error switch
    {
        DeskOperationException or DeskInputException or BluetoothTransportException or CloudSessionException or LoginException => error.Message,
        DialogCanceledException => Lang.T("Prijava je otkazana."),
        OperationCanceledException or TimeoutException => Lang.T("Isteklo je vreme za odgovor. Proverite vezu ili ponovo pokrenite postupak."),
        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } =>
            Lang.T("Windows nije mogao da proveri HTTPS sertifikat uređaja. Koristite adresu sa pouzdanim sertifikatom ili Bluetooth."),
        HttpRequestException { StatusCode: { } code } => Lang.F($"Uređaj je vratio HTTP {(int)code}."),
        HttpRequestException or SocketException => Lang.T("Mrežna veza nije uspostavljena. Proverite adresu i vezu."),
        JsonException or InvalidDataException => Lang.T("Primljeni podaci nisu u očekivanom formatu."),
        UnauthorizedAccessException => Lang.T("Windows je odbio pristup potrebnom resursu."),
        IOException => Lang.T("Došlo je do greške pri čitanju ili upisu podataka."),
        UriFormatException => Lang.T("Uneta adresa nema ispravan format."),
        Win32Exception => Lang.T("Windows nije mogao da izvrši traženu radnju."),
        _ => Lang.T("Radnja nije uspela zbog neočekivane greške.")
    };
}
