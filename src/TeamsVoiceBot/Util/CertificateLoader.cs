using System.Security.Cryptography.X509Certificates;

namespace TeamsVoiceBot.Util;

/// <summary>
/// Chargement du certificat TLS depuis le magasin de certificats de la machine.
/// </summary>
public static class CertificateLoader
{
    /// <summary>
    /// Recherche le certificat par empreinte dans LocalMachine\My.
    /// </summary>
    /// <exception cref="InvalidOperationException">Certificat introuvable, ambigu ou sans clé privée.</exception>
    public static X509Certificate2 LoadFromStore(string? thumbprint)
    {
        if (string.IsNullOrWhiteSpace(thumbprint))
        {
            throw new InvalidOperationException("CertificateThumbprint n'est pas configuré.");
        }

        // Les empreintes copiées depuis certmgr.msc contiennent parfois des espaces ou un caractère invisible.
        var normalized = new string(thumbprint.Where(Uri.IsHexDigit).ToArray());

        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly);

        var certificates = store.Certificates.Find(X509FindType.FindByThumbprint, normalized, validOnly: false);
        if (certificates.Count == 0)
        {
            throw new InvalidOperationException(
                $"Aucun certificat avec l'empreinte '{normalized}' n'a été trouvé dans le magasin LocalMachine\\My. " +
                "Installez le certificat PFX (avec sa clé privée) dans ce magasin, puis vérifiez son empreinte.");
        }

        if (certificates.Count > 1)
        {
            throw new InvalidOperationException(
                $"Plusieurs certificats ({certificates.Count}) correspondent à l'empreinte '{normalized}'. Supprimez les doublons.");
        }

        var certificate = certificates[0];
        if (!certificate.HasPrivateKey)
        {
            throw new InvalidOperationException(
                $"Le certificat '{normalized}' ne contient pas de clé privée accessible au compte du service. " +
                "Réimportez le PFX avec la clé privée exportable/accessible, ou accordez les droits de lecture de la clé au compte du service.");
        }

        return certificate;
    }
}
