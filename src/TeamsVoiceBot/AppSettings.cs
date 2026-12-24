namespace TeamsVoiceBot;

/// <summary>
/// Comportement vocal du bot.
/// </summary>
public enum BotMode
{
    /// <summary>Le bot renvoie aux participants l'audio brut qu'il reçoit (écho, sans traitement).</summary>
    Echo,

    /// <summary>Reconnaissance vocale (STT) puis synthèse vocale (TTS) : le bot répète ce qu'il a compris avec sa propre voix.</summary>
    SpeechEcho,

    /// <summary>Reconnaissance vocale (STT), réponse générée par un LLM compatible OpenAI, puis synthèse vocale (TTS).</summary>
    Assistant,

    /// <summary>Détecte des mots-clés (alarmes, trunks, historique…) et répond une confirmation d'intention.</summary>
    Keywords,
}

/// <summary>
/// Paramètres de l'application (section "AppSettings" de appsettings.json, variables d'environnement
/// préfixées par "AppSettings__" ou fichier .env en développement).
/// </summary>
public sealed class AppSettings
{
    /// <summary>Nom de la section de configuration.</summary>
    public const string SectionName = "AppSettings";

    // ---------------------------------------------------------------------
    // Enregistrement Azure Bot / Microsoft Entra ID
    // ---------------------------------------------------------------------

    /// <summary>Application (client) ID de l'application Entra ID / Azure Bot.</summary>
    public string AadAppId { get; set; } = string.Empty;

    /// <summary>Secret client de l'application Entra ID.</summary>
    public string AadAppSecret { get; set; } = string.Empty;

    /// <summary>Tenant ID (optionnel). Vide = "common" (application multi-tenant).</summary>
    public string? AadTenantId { get; set; }

    /// <summary>Cloud communications : Public (défaut), GCCH, DoD ou China.</summary>
    public string Cloud { get; set; } = "Public";

    // ---------------------------------------------------------------------
    // Réseau / hébergement
    // ---------------------------------------------------------------------

    /// <summary>Nom DNS public du point de terminaison de signalisation (ex. bot.contoso.com), sans https://.</summary>
    public string ServiceDnsName { get; set; } = string.Empty;

    /// <summary>
    /// Nom DNS public utilisé pour le flux média (certificat TLS associé).
    /// En production, vaut ServiceDnsName par défaut. En développement local (ngrok TCP), c'est le nom
    /// qui pointe vers le tunnel TCP (ex. tcp.contoso.com).
    /// </summary>
    public string? MediaDnsName { get; set; }

    /// <summary>Empreinte du certificat TLS (magasin LocalMachine\My) correspondant à ServiceDnsName / MediaDnsName.</summary>
    public string? CertificateThumbprint { get; set; }

    /// <summary>Port externe HTTPS de signalisation (443 derrière un load balancer / ngrok).</summary>
    public int BotInstanceExternalPort { get; set; } = 443;

    /// <summary>Port interne HTTPS d'écoute (instance).</summary>
    public int BotInternalPort { get; set; } = 9441;

    /// <summary>Port interne d'écoute de la signalisation d'appel (load balancé depuis BotInstanceExternalPort).</summary>
    public int BotCallingInternalPort { get; set; } = 9442;

    /// <summary>Port UDP interne du média (MediaPlatform).</summary>
    public int MediaInternalPort { get; set; } = 8445;

    /// <summary>Port public du média (celui exposé sur Internet, mappé vers MediaInternalPort).</summary>
    public int MediaInstanceExternalPort { get; set; } = 8445;

    /// <summary>
    /// Mode développement local : écoute HTTP (TLS terminé par ngrok), ports externes forcés à 443,
    /// pas de certificat Kestrel. Ne pas utiliser en production.
    /// </summary>
    public bool UseLocalDevSettings { get; set; }

    // ---------------------------------------------------------------------
    // Comportement
    // ---------------------------------------------------------------------

    /// <summary>Mode de fonctionnement : Echo, SpeechEcho ou Assistant.</summary>
    public BotMode Mode { get; set; } = BotMode.Echo;

    // ---------------------------------------------------------------------
    // Moteurs vocaux (modes SpeechEcho et Assistant)
    // ---------------------------------------------------------------------

    /// <summary>
    /// Moteur de reconnaissance et de synthèse vocales : Auto (défaut : Azure si une clé Speech est
    /// configurée, sinon local open source), Azure ou Local.
    /// </summary>
    public string SpeechProvider { get; set; } = "Auto";

    /// <summary>Langue de reconnaissance et de synthèse Azure (ex. fr-FR). Ignorée par les moteurs locaux (la langue est celle du modèle).</summary>
    public string BotLanguage { get; set; } = "fr-FR";

    /// <summary>Voix neuronale Azure française (optionnel, ex. fr-FR-DeniseNeural). Vide = voix par défaut de la langue.</summary>
    public string? SpeechVoiceName { get; set; }

    /// <summary>Voix neuronale Azure anglaise (optionnel, défaut : en-US-AriaNeural).</summary>
    public string? SpeechVoiceNameEnglish { get; set; }

    /// <summary>Clé de la ressource Azure AI Speech (mode Azure).</summary>
    public string? SpeechConfigKey { get; set; }

    /// <summary>Région de la ressource Azure AI Speech (ex. francecentral, westeurope).</summary>
    public string? SpeechConfigRegion { get; set; }

    /// <summary>Dossier du modèle Vosk (reconnaissance vocale locale), ex. tools\vosk\vosk-model-fr-0.22.</summary>
    public string? VoskModelPath { get; set; }

    /// <summary>Dossier du modèle Vosk anglais (utilisé pour le choix de langue et les conversations en anglais).</summary>
    public string? VoskEnglishModelPath { get; set; }

    /// <summary>
    /// Silence (ms) après une prise de parole qui marque la fin d'énoncé côté Vosk.
    /// Plus court = plus réactif, mais risque de couper sur une hésitation (défaut : 500).
    /// </summary>
    public int VoskEndOfSpeechSilenceMs { get; set; } = 500;

    /// <summary>
    /// Au premier prompt, le bot demande la langue désirée (français ou English) puis poursuit
    /// dans la langue choisie (reconnaissance, réponses et voix). Défaut : true.
    /// </summary>
    public bool AskLanguageOnFirstPrompt { get; set; } = true;

    /// <summary>
    /// Envoie l'audio synthétisé à Teams au fil de l'eau (pendant la synthèse) au lieu d'attendre
    /// la fin de la phrase. Plus réactif, mais expérimental selon les environnements (défaut : false).
    /// </summary>
    public bool StreamTtsAudio { get; set; }

    /// <summary>
    /// Dossier du journal fichier quotidien. Vide = %ProgramData%\TeamsVoiceBot\logs.
    /// </summary>
    public string? LogDirectory { get; set; }

    /// <summary>Chemin de piper.exe (synthèse vocale locale).</summary>
    public string? PiperExePath { get; set; }

    /// <summary>Chemin du modèle de voix Piper française (.onnx ; le fichier .onnx.json doit être à côté).</summary>
    public string? PiperVoicePath { get; set; }

    /// <summary>Chemin du modèle de voix Piper anglaise (.onnx, ex. en_US-lessac-medium.onnx).</summary>
    public string? PiperEnglishVoicePath { get; set; }

    /// <summary>True si le moteur vocal choisi est Azure AI Speech (clé Speech configurée en mode Auto, ou mode Azure explicite).</summary>
    public bool UsesAzureSpeech =>
        string.Equals(SpeechProvider?.Trim(), "Azure", StringComparison.OrdinalIgnoreCase) ||
        (string.Equals(SpeechProvider?.Trim(), "Auto", StringComparison.OrdinalIgnoreCase) &&
         !string.IsNullOrWhiteSpace(SpeechConfigKey));

    /// <summary>Phrase prononcée par le bot dès que le canal audio est actif (optionnel, modes SpeechEcho/Assistant).</summary>
    public string? GreetingText { get; set; }

    // ---------------------------------------------------------------------
    // LLM compatible OpenAI (mode Assistant)
    // ---------------------------------------------------------------------

    /// <summary>URL complète du point de terminaison Chat Completions (ex. https://api.openai.com/v1/chat/completions).</summary>
    public string? LlmEndpoint { get; set; }

    /// <summary>Clé API du LLM.</summary>
    public string? LlmApiKey { get; set; }

    /// <summary>En-tête HTTP utilisé pour la clé : "Authorization" (Bearer, défaut) ou "api-key" (Azure OpenAI classique).</summary>
    public string? LlmApiKeyHeader { get; set; } = "Authorization";

    /// <summary>Nom du modèle / déploiement (ex. gpt-4o-mini).</summary>
    public string? LlmModel { get; set; }

    /// <summary>Invite système décrivant le rôle et le style du bot.</summary>
    public string? LlmSystemPrompt { get; set; }

    /// <summary>Nombre maximal de jetons générés par réponse.</summary>
    public int LlmMaxTokens { get; set; } = 250;

    /// <summary>Nombre de tours de conversation conservés dans le contexte (1 tour = question + réponse).</summary>
    public int LlmHistoryTurns { get; set; } = 6;

    /// <summary>Délai maximal (secondes) d'attente de la réponse du LLM.</summary>
    public int LlmTimeoutSeconds { get; set; } = 30;

    // ---------------------------------------------------------------------
    // Sécurité des points de terminaison d'administration
    // ---------------------------------------------------------------------

    /// <summary>
    /// Clé API attendue dans l'en-tête "X-Api-Key" pour POST/DELETE/GET /api/calls.
    /// Vivement recommandée en production. Vide = points de terminaison d'administration non protégés.
    /// </summary>
    public string? AdminApiKey { get; set; }

    /// <summary>
    /// Applique les valeurs calculées. En développement local, le port interne devient le port d'écoute
    /// unique et le port externe est forcé à 443 (tunnel ngrok). En production, MediaDnsName vaut
    /// ServiceDnsName par défaut.
    /// </summary>
    public void ApplyLocalDevOverrides()
    {
        // Normalise l'empreinte du certificat (supprime espaces et caractères invisibles, met en majuscules).
        if (!string.IsNullOrWhiteSpace(CertificateThumbprint))
        {
            CertificateThumbprint = new string(CertificateThumbprint.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        }

        if (UseLocalDevSettings)
        {
            BotInstanceExternalPort = 443;
            BotInternalPort = BotCallingInternalPort;
        }
        else if (string.IsNullOrWhiteSpace(MediaDnsName))
        {
            MediaDnsName = ServiceDnsName;
        }
    }
}

/// <summary>
/// Validation métier des paramètres (les DataAnnotations ne permettent pas les règles conditionnelles).
/// </summary>
public static class AppSettingsValidation
{
    private static readonly string[] SupportedClouds = ["Public", "GCCH", "DoD", "China"];

    /// <summary>Retourne la liste des erreurs de configuration (vide si tout est valide).</summary>
    public static IReadOnlyList<string> Validate(AppSettings s)
    {
        var errors = new List<string>();

        // --- Azure Bot / Entra ID ---
        if (string.IsNullOrWhiteSpace(s.AadAppId) || !Guid.TryParse(s.AadAppId, out _))
        {
            errors.Add("AadAppId est obligatoire et doit être un GUID (Application (client) ID de l'application Entra ID).");
        }

        if (string.IsNullOrWhiteSpace(s.AadAppSecret))
        {
            errors.Add("AadAppSecret est obligatoire (secret client de l'application Entra ID).");
        }

        if (!SupportedClouds.Contains(s.Cloud?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            errors.Add($"Cloud invalide : '{s.Cloud}'. Valeurs acceptées : {string.Join(", ", SupportedClouds)}.");
        }

        // --- Réseau ---
        if (string.IsNullOrWhiteSpace(s.ServiceDnsName))
        {
            errors.Add("ServiceDnsName est obligatoire (nom DNS public du bot, par exemple bot.contoso.com).");
        }
        else if (s.ServiceDnsName.Contains("://", StringComparison.Ordinal) || s.ServiceDnsName.Contains('/'))
        {
            errors.Add("ServiceDnsName doit être un simple nom d'hôte, sans schéma (https://) ni chemin.");
        }

        if (string.IsNullOrWhiteSpace(s.MediaDnsName))
        {
            errors.Add("MediaDnsName est obligatoire : en production il est déduit de ServiceDnsName ; en développement local (UseLocalDevSettings=true), indiquez le nom DNS public du tunnel TCP média.");
        }

        if (string.IsNullOrWhiteSpace(s.CertificateThumbprint))
        {
            errors.Add("CertificateThumbprint est obligatoire : empreinte du certificat TLS (magasin LocalMachine\\My) correspondant à ServiceDnsName / MediaDnsName.");
        }

        ValidatePort(errors, nameof(s.BotInstanceExternalPort), s.BotInstanceExternalPort);
        ValidatePort(errors, nameof(s.BotInternalPort), s.BotInternalPort);
        ValidatePort(errors, nameof(s.BotCallingInternalPort), s.BotCallingInternalPort);
        ValidatePort(errors, nameof(s.MediaInternalPort), s.MediaInternalPort);
        ValidatePort(errors, nameof(s.MediaInstanceExternalPort), s.MediaInstanceExternalPort);

        if (s.Mode == BotMode.Echo)
        {
            // Aucun réglage supplémentaire requis : l'audio est renvoyé tel quel.
        }
        else
        {
            var provider = (s.SpeechProvider ?? "Auto").Trim();
            if (!provider.Equals("Auto", StringComparison.OrdinalIgnoreCase) &&
                !provider.Equals("Azure", StringComparison.OrdinalIgnoreCase) &&
                !provider.Equals("Local", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"SpeechProvider invalide : '{s.SpeechProvider}'. Valeurs acceptées : Auto, Azure, Local.");
            }
            else if (s.UsesAzureSpeech)
            {
                if (string.IsNullOrWhiteSpace(s.SpeechConfigKey))
                {
                    errors.Add($"SpeechConfigKey est obligatoire en mode {s.Mode} avec Azure AI Speech (ou passez SpeechProvider=Local).");
                }

                if (string.IsNullOrWhiteSpace(s.SpeechConfigRegion))
                {
                    errors.Add($"SpeechConfigRegion est obligatoire en mode {s.Mode} avec Azure AI Speech.");
                }

                if (string.IsNullOrWhiteSpace(s.BotLanguage))
                {
                    errors.Add("BotLanguage est obligatoire en mode SpeechEcho/Assistant avec Azure AI Speech (par exemple fr-FR).");
                }
            }
            else
            {
                // Moteurs locaux open source (Vosk + Piper).
                if (string.IsNullOrWhiteSpace(s.VoskModelPath) || !Directory.Exists(s.VoskModelPath))
                {
                    errors.Add($"VoskModelPath doit pointer vers un modèle Vosk existant en mode {s.Mode} local (ex. tools\\vosk\\vosk-model-small-fr-0.22).");
                }

                if (string.IsNullOrWhiteSpace(s.PiperExePath) || !File.Exists(s.PiperExePath))
                {
                    errors.Add("PiperExePath doit pointer vers piper.exe existant en mode vocal local.");
                }

                if (string.IsNullOrWhiteSpace(s.PiperVoicePath) || !File.Exists(s.PiperVoicePath))
                {
                    errors.Add("PiperVoicePath doit pointer vers un modèle de voix Piper (.onnx) existant en mode vocal local.");
                }

                if (s.AskLanguageOnFirstPrompt)
                {
                    if (string.IsNullOrWhiteSpace(s.VoskEnglishModelPath) || !Directory.Exists(s.VoskEnglishModelPath))
                    {
                        errors.Add("VoskEnglishModelPath doit pointer vers le modèle Vosk anglais (ex. tools\\vosk\\vosk-model-small-en-us-0.15) quand AskLanguageOnFirstPrompt=true.");
                    }

                    if (string.IsNullOrWhiteSpace(s.PiperEnglishVoicePath) || !File.Exists(s.PiperEnglishVoicePath))
                    {
                        errors.Add("PiperEnglishVoicePath doit pointer vers une voix Piper anglaise (.onnx, ex. tools\\voices\\en_US-lessac-medium.onnx) quand AskLanguageOnFirstPrompt=true.");
                    }
                }
            }
        }

        if (s.Mode == BotMode.Assistant)
        {
            if (!Uri.TryCreate(s.LlmEndpoint, UriKind.Absolute, out var llmUri) ||
                (llmUri.Scheme != Uri.UriSchemeHttps && llmUri.Scheme != Uri.UriSchemeHttp))
            {
                errors.Add("LlmEndpoint est obligatoire en mode Assistant et doit être une URL absolue http(s) (ex. https://api.openai.com/v1/chat/completions).");
            }

            if (string.IsNullOrWhiteSpace(s.LlmApiKey))
            {
                errors.Add("LlmApiKey est obligatoire en mode Assistant.");
            }

            if (string.IsNullOrWhiteSpace(s.LlmModel))
            {
                errors.Add("LlmModel est obligatoire en mode Assistant (nom du modèle ou du déploiement).");
            }

            if (s.LlmMaxTokens <= 0)
            {
                errors.Add("LlmMaxTokens doit être strictement positif.");
            }

            if (s.LlmHistoryTurns < 0)
            {
                errors.Add("LlmHistoryTurns ne peut pas être négatif.");
            }

            if (s.LlmTimeoutSeconds <= 0)
            {
                errors.Add("LlmTimeoutSeconds doit être strictement positif.");
            }
        }

        return errors;
    }

    private static void ValidatePort(List<string> errors, string name, int value)
    {
        if (value < 1 || value > 65535)
        {
            errors.Add($"{name} doit être un port TCP/UDP valide (1-65535), valeur actuelle : {value}.");
        }
    }
}
