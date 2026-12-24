# TeamsVoiceBot — Bot vocal Microsoft Teams (Microsoft Graph Real-time Media)

Bot vocal .NET 10 pour Microsoft Teams, basé sur la plateforme **Microsoft Graph Real-time Media**
(`Microsoft.Graph.Communications.Calls.Media` + `Microsoft.Skype.Bots.Media`) et sur l'exemple officiel
[EchoBot](https://github.com/microsoftgraph/microsoft-graph-comms-samples/tree/master/Samples/PublicSamples/EchoBot)
du dépôt [microsoft-graph-comms-samples](https://github.com/microsoftgraph/microsoft-graph-comms-samples).

Le bot rejoint une réunion Teams (ou répond à un appel entrant) avec un flux audio bidirectionnel
temps réel, puis :

| Mode | Comportement |
| --- | --- |
| `Echo` | Renvoie aux participants l'audio brut reçu (écho). Idéal pour valider la chaîne technique ; à réserver aux tests (risque de larsen si le haut-parleur est proche du micro). |
| `SpeechEcho` | Reconnaissance vocale → synthèse vocale : le bot répète avec sa propre voix. |
| `Assistant` | Reconnaissance vocale → réponse générée par un LLM compatible OpenAI → synthèse vocale. |
| `Keywords` | Reconnaissance vocale → détection de mots-clés (alarmes, trunks, historique/logs — ou alarms, trunks, history/logs en anglais) → confirmation d'intention en synthèse vocale. |

**Choix de la langue au premier prompt** (`AskLanguageOnFirstPrompt=true`, actif par défaut) : le message d'accueil demande la langue désirée (« Pour continuer en français, dites français. To continue in English, say English. »). Dès que vous dites « français »/« French » ou « English »/« anglais », le bot confirme dans la langue choisie puis bascule pour tout l'appel : reconnaissance vocale, réponses et voix de synthèse dans cette langue. Le prompt français dit « la société **Actisse** » (graphie volontaire pour que le S final soit prononcé par la synthèse vocale).

Un message d'accueil (`GreetingText`) peut être prononcé dès que le canal audio est actif (modes `SpeechEcho` et `Assistant`).

**Version actuelle : `1.0.0`** — voir [CHANGELOG.md](CHANGELOG.md). La version est exposée par `GET /health` (champ `version`), journalisée au démarrage, et correspond au tag GitHub `v1.0.0` et à sa release.

---

## 1. État d'avancement

**Réalisé et validé sur ce serveur (Windows Server 2025, .NET SDK 10.0.405) :**

- Projet complet `src/TeamsVoiceBot` (ASP.NET Core + service Windows) compilant sans avertissement.
- Authentification moderne du SDK (`SetAuthentication` + `BearerTokenAuthenticator` + `MsalTokenProvider`),
  validation des jetons entrants assurée par le SDK.
- Modes `Echo`, `SpeechEcho`, `Assistant`, message d'accueil, gestion des doublons de participation,
  KeepAlive des appels, arrêt propre des flux média.
- Points de terminaison d'administration protégés par clé API (`X-Api-Key`), Swagger en développement, `/health`.
- Tests unitaires : **43 tests passés** (`dotnet test`).
- Tests de fumée exécutés :
  - erreurs de configuration explicites au démarrage ;
  - démarrage réel du bot + initialisation de la **Real-time Media Platform** (`NativeMedia.dll` chargée) ;
  - mode développement local (HTTP + `.env` + Swagger) ;
  - mode production (HTTPS avec certificat du magasin `LocalMachine\My`, écoute sur les deux ports internes) ;
  - `/health`, filtre `X-Api-Key`, validation des URL de réunion, `/api/calling/*` non authentifié → **401** avec `WWW-Authenticate`.

**Reste à faire (nécessite vos accès / votre tenant) :**

1. Créer l'application Entra ID + la ressource Azure Bot, accorder le consentement administrateur (section 3).
2. Fournir les secrets (`AadAppId`, `AadAppSecret`, éventuellement clé Azure Speech et clé LLM).
3. Rendre le serveur joignable depuis Internet sur un nom DNS public avec un certificat de CA reconnu
   (section 5) : NAT/redirections de ports ou ngrok pour des tests locaux.
4. Lancer un premier test réel dans une réunion Teams : `POST /api/calls` avec l'URL de la réunion.

> La plateforme Real-time Media pour bots est en **préversion développeur** côté Microsoft ; la documentation
> Microsoft précise que les charges de production doivent être hébergées sur une machine Windows Server Azure.
> Un déploiement on-premise convient au développement et aux tests.

---

## 2. Architecture

```
Teams / Microsoft Graph Calling Service
        │  notifications HTTPS (jetons Entra ID / OID validés par le SDK)
        ▼
┌─────────────────────────────────────────────────────────────────────┐
│  TeamsVoiceBot.exe (Kestrel, service Windows ou console)            │
│                                                                     │
│  PlatformCallController   /api/calling, /api/calling/notification   │
│  CallsController          /api/calls (+ alias /joinCall)  [X-Api-Key]│
│  HealthController         /health                                    │
│                                                                     │
│  BotService  ── ICommunicationsClient (Graph) + MediaPlatform       │
│     │  Calls.OnIncoming / OnUpdated                                  │
│     ▼                                                                │
│  CallHandler (KeepAlive 10 min, participants)                        │
│     ▼                                                                │
│  BotMediaStream ── IAudioSocket (UDP 8445)                           │
│     │  Echo      : PCM reçu ──► AudioVideoFramePlayer ──► Teams      │
│     │  Speech    : PCM reçu ──► SpeechService                        │
│     │                    Azure Speech STT ──► ConversationService    │
│     │                    (écho ou LLM)     ──► Azure Speech TTS      │
│     │                    ──► AudioVideoFramePlayer ──► Teams         │
└─────────────────────────────────────────────────────────────────────┘
```

Arborescence :

```
TeamsVoiceBot.slnx
src/TeamsVoiceBot/
  Program.cs                     Hôte, configuration, Kestrel (HTTP/HTTPS), injection de dépendances
  AppSettings.cs                 Paramètres + validation métier
  Controllers/                   PlatformCallController, CallsController, HealthController
  Bot/                           BotService, CallHandler, BotMediaStream, BotMediaLogger, HeartbeatHandler
  Media/                         SpeechService, IConversationService, EchoConversationService,
                                 OpenAiConversationService, ConversationServiceFactory
  Models/                        JoinCallBody, JoinInfo, Meeting
  Security/ApiKeyAuthFilter.cs   Protection de /api/calls par X-Api-Key
  Util/                          CertificateLoader, AudioBufferFactory, HttpHelpers, ExceptionExtensions
  appsettings.json, .env.example, Properties/launchSettings.json
tests/TeamsVoiceBot.Tests/       Tests xUnit (JoinInfo, AppSettings, LLM, buffers audio)
scripts/
  install-service.ps1            Publication + création du service Windows
  uninstall-service.ps1          Suppression du service Windows
  sync-env-to-machine.ps1        Recopie .env -> variables machine AppSettings__* (+ redémarrage du service)
  ngrok.example.yml              Exemple de tunnels ngrok pour le développement local
```

Principales différences par rapport à l'exemple EchoBot d'origine :

- Packages à jour : `Microsoft.Graph.Communications.Calls.Media` **1.2.0.18774** (décembre 2026),
  `Microsoft.Skype.Bots.Media` **1.34.0.2-preview** référencé **directement** (obligatoire pour que les binaires
  natifs `NativeMedia.dll`, `RtmCodecs.dll`, `skypert.dll`, modèles…) soient copiés à la sortie), `Microsoft.CognitiveServices.Speech` 1.53.2.
- Authentification moderne (`MsalTokenProvider`, `BearerTokenAuthenticator`) au lieu du `AuthenticationProvider` maison obsolète.
- Correction de la chaîne vocale : la reconnaissance continue ne bloque plus le flux audio entrant, la synthèse
  et l'envoi des tampons sont sérialisés, la sortie TTS est forcée en WAV PCM 16 kHz mono, le dernier tampon est complété, le service vocal est libéré à la fin de l'appel.
- Mode `Assistant` (LLM compatible OpenAI) avec historique court par appel.
- Sécurité : clé API sur `/api/calls`, réponse HTTP des webhooks recopiée fidèlement (statut, en-têtes, corps).
- Scripts d'installation en service Windows, Swagger, `/health` enrichi, réponses d'erreur JSON claires.

---

## 3. Prérequis Azure / Microsoft 365

- Un tenant Microsoft 365 avec Teams et au moins un compte autorisé à créer des réunions.
- Un abonnement Azure (pour la ressource **Azure Bot**).
- Les rôles permettant de créer une application Entra ID, d'ajouter des permissions applicatives et d'accorder le consentement administrateur (Global Administrator ou Privileged Role Administrator pour le consentement).
- Pour les modes `SpeechEcho` / `Assistant` : soit une ressource **Azure AI Speech** (clé + région), soit les **moteurs locaux open source** Vosk + Piper (aucune clé, voir 4.2).
- Pour le mode `Assistant` : un accès à un point de terminaison LLM compatible OpenAI (OpenAI, Azure OpenAI, Azure AI Foundry, etc.).

### 3.1 Application Microsoft Entra ID

1. Portail Azure → **Microsoft Entra ID → Inscriptions d'applications → Nouvelle inscription**.
   - Nom : `TeamsVoiceBot`.
   - Type de comptes : selon votre besoin (mono-tenant ou multi-tenant).
   - Pas d'URI de redirection nécessaire.
2. Notez **l'ID d'application (client)** (`AadAppId`) et **l'ID de l'annuaire (locataire)** (`AadTenantId`, facultatif).
3. **Certificats et secrets → Nouveau secret client** : créez un secret et notez immédiatement sa **valeur** (`AadAppSecret`).
4. **Autorisations d'API → Ajouter une autorisation → Microsoft Graph → Autorisations d'application** :
   - `Calls.AccessMedia.All` (accès aux flux média) ;
   - `Calls.JoinGroupCall.All` (rejoindre des réunions en tant qu'application) ;
   - `Calls.JoinGroupCallAsGuest.All` (nécessaire si vous utilisez `displayName` pour rejoindre en invité anonyme) ;
   - `Calls.Initiate.All` / `Calls.InitiateGroupCall.All` uniquement si vous ajoutez plus tard des appels sortants.
5. Cliquez sur **Accorder le consentement de l'administrateur** pour le tenant (ou utilisez l'URL
   `https://login.microsoftonline.com/<tenant>/adminconsent?client_id=<AadAppId>`).

### 3.2 Ressource Azure Bot

1. Portail Azure → **Créer une ressource → Azure Bot**.
2. Dans l'onglet **Application type** / configuration, choisissez **Use existing app registration** et renseignez
   l'`AadAppId` et le tenant créés ci-dessus (la création d'une identité managée affectée à l'utilisateur est demandée par le portail actuel : suivez l'assistant).
3. Une fois la ressource créée, ouvrez **Canaux (Channels)** → activez **Microsoft Teams**.
4. Dans l'onglet **Calling** de la chaîne Teams (ou dans la configuration de l'appel du bot), renseignez le **Webhook d'appel** :
   `https://<ServiceDnsName>/api/calling` (sans slash final) et activez les appels.
   - `https://<ServiceDnsName>/api/calling/notification` est l'URL de notification utilisée par le client pour les appels que le bot rejoint lui-même.
5. Le bot n'a pas besoin d'être publié dans le magasin Teams pour **rejoindre des réunions** via `POST /api/calls`
   (permissions applicatives + consentement administrateur suffisent). Pour qu'un utilisateur puisse **appeler directement le bot** dans Teams, il faut installer/publier une application Teams contenant le bot dans le tenant (hors périmètre de ce projet).

> Les libellés du portail Azure évoluent régulièrement ; en cas d'écart, reportez-vous au guide officiel :
> <https://microsoftgraph.github.io/microsoft-graph-comms-samples/docs/articles/calls/register-calling-bot.html>.

---

## 4. Configuration

Les paramètres sont lus, par ordre de priorité croissante :

1. `appsettings.json` (section `AppSettings`) ;
2. variables d'environnement préfixées `AppSettings__` (les `__` remplacent les `:` de la hiérarchie .NET) ;
3. fichier `.env` placé dans le dossier courant ou à côté de l'exécutable, **uniquement quand `ASPNETCORE_ENVIRONMENT=Development`**
   (c'est le cas avec `dotnet run` grâce à `Properties/launchSettings.json`).

En cas de configuration incomplète, le processus s'arrête immédiatement en listant **toutes** les valeurs manquantes ou invalides.

### 4.1 Variables

| Variable (`AppSettings__...`) | Obligatoire | Défaut | Description |
| --- | --- | --- | --- |
| `AadAppId` | oui | — | Application (client) ID de l'application Entra ID (GUID). |
| `AadAppSecret` | oui | — | Valeur du secret client Entra ID. |
| `AadTenantId` | non | `common` | Tenant utilisé pour l'autorité MSAL. |
| `Cloud` | non | `Public` | `Public`, `GCCH`, `DoD` ou `China`. |
| `ServiceDnsName` | oui | — | Nom DNS public de signalisation (ex. `bot.contoso.com`), sans `https://`. |
| `MediaDnsName` | oui* | `ServiceDnsName` en production | Nom DNS public du flux média (certificat TLS associé). Obligatoire en dev local (tunnel TCP). |
| `CertificateThumbprint` | oui | — | Empreinte du certificat TLS (magasin `LocalMachine\My`). |
| `BotInstanceExternalPort` | non | `443` | Port HTTPS externe de signalisation (forcé à 443 en dev local). |
| `BotCallingInternalPort` | non | `9442` | Port interne d'écoute de la signalisation (Kestrel). |
| `BotInternalPort` | non | `9441` | Second port interne HTTPS (forcé égal à `BotCallingInternalPort` en dev local). |
| `MediaInternalPort` | non | `8445` | Port interne de la plateforme média (UDP/TCP). |
| `MediaInstanceExternalPort` | non | `8445` | Port média public mappé vers `MediaInternalPort` (port distant du tunnel TCP en dev local). |
| `UseLocalDevSettings` | non | `false` | Mode développement : HTTP sur `BotCallingInternalPort`, ports externes forcés à 443. |
| `Mode` | non | `Echo` | `Echo`, `SpeechEcho` ou `Assistant`. |
| `SpeechProvider` | non | `Auto` | Moteur vocal : `Auto` (Azure si clé Speech, sinon local), `Azure`, `Local`. |
| `BotLanguage` | non | `fr-FR` | Langue STT/TTS (Azure uniquement ; les moteurs locaux utilisent la langue de leur modèle). |
| `SpeechVoiceName` | non | voix par défaut | Voix neuronale Azure française, ex. `fr-FR-DeniseNeural`. |
| `SpeechVoiceNameEnglish` | non | `en-US-AriaNeural` | Voix neuronale Azure anglaise. |
| `SpeechConfigKey` | si Azure | — | Clé Azure AI Speech. |
| `SpeechConfigRegion` | si Azure | — | Région Azure AI Speech (ex. `francecentral`). |
| `VoskModelPath` | si local | — | Dossier du modèle Vosk français, ex. `tools\vosk\vosk-model-fr-0.22`. |
| `VoskEnglishModelPath` | si local + choix de langue | — | Dossier du modèle Vosk anglais, ex. `tools\vosk\vosk-model-small-en-us-0.15`. |
| `PiperExePath` | si local | — | Chemin de `piper.exe`. |
| `PiperVoicePath` | si local | — | Voix Piper française `.onnx` (le `.onnx.json` doit être à côté). |
| `PiperEnglishVoicePath` | si local + choix de langue | — | Voix Piper anglaise `.onnx`, ex. `tools\voices\en_US-lessac-medium.onnx`. |
| `AskLanguageOnFirstPrompt` | non | `true` | Au premier prompt, demander la langue (français ou English) puis converser dans la langue choisie. |
| `VoskEndOfSpeechSilenceMs` | non | `500` | Silence (ms) marquant la fin d'énoncé côté Vosk (350 en production sur ce serveur). |
| `StreamTtsAudio` | non | `false` | Envoie l'audio synthétisé à Teams pendant la synthèse (plus réactif). |
| `GreetingText` | non | — | Phrase prononcée à l'activation du canal audio. |
| `LlmEndpoint` | si Assistant | — | URL Chat Completions complète. |
| `LlmApiKey` | si Assistant | — | Clé API LLM. |
| `LlmApiKeyHeader` | non | `Authorization` | `Authorization` (Bearer) ou `api-key` (Azure OpenAI classique). |
| `LlmModel` | si Assistant | — | Modèle ou nom de déploiement. |
| `LlmSystemPrompt` | non | — | Rôle et style du bot. |
| `LlmMaxTokens` | non | `250` | Longueur maximale des réponses. |
| `LlmHistoryTurns` | non | `6` | Nombre de tours conservés par appel. |
| `LlmTimeoutSeconds` | non | `30` | Délai maximal d'attente du LLM. |
| `AdminApiKey` | recommandé | — | Clé attendue dans l'en-tête `X-Api-Key` pour `/api/calls`. Vide = endpoints d'administration non protégés (avertissement au démarrage). |

Variables d'environnement machine (service Windows) :

```powershell
setx /M AppSettings__AadAppId "xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx"
setx /M AppSettings__AadAppSecret "..."
setx /M AppSettings__ServiceDnsName "bot.contoso.com"
setx /M AppSettings__CertificateThumbprint "AABBCC..."
setx /M AppSettings__Mode "Assistant"
setx /M AppSettings__BotLanguage "fr-FR"
setx /M AppSettings__SpeechVoiceName "fr-FR-DeniseNeural"
setx /M AppSettings__SpeechConfigKey "..."
setx /M AppSettings__SpeechConfigRegion "francecentral"
setx /M AppSettings__GreetingText "Bonjour, je suis votre assistant vocal. Que puis-je faire pour vous ?"
setx /M AppSettings__LlmEndpoint "https://api.openai.com/v1/chat/completions"
setx /M AppSettings__LlmApiKey "..."
setx /M AppSettings__LlmModel "gpt-4o-mini"
setx /M AppSettings__LlmSystemPrompt "Tu es un assistant vocal utile et concis. Reponds en francais en une ou deux phrases courtes."
setx /M AppSettings__AdminApiKey "..."
```

### 4.2 Moteurs vocaux locaux (open source, sans clé)

La couche vocale est interchangeable. Sans clé Azure Speech (ou avec `SpeechProvider=Local`), le bot utilise deux moteurs locaux hors ligne :

- **Reconnaissance** : [Vosk](https://alphacephei.com/vosk/) (modèle français `vosk-model-fr-0.22` — le plus précis — et modèle anglais léger `vosk-model-small-en-us-0.15`) ;
- **Synthèse** : [Piper](https://github.com/rhasspy/piper) (voix neuronales `fr_FR-tom-medium` et `en_US-lessac-medium`), avec rééchantillonnage vers 16 000 Hz (44 100 ou 22 050 Hz → 16 000 Hz).
- **Bilingue** : si `AskLanguageOnFirstPrompt=true`, les deux modèles de reconnaissance écoutent jusqu'au choix de langue (« français » ou « English »), puis seuls les moteurs de la langue choisie restent actifs (voir « Choix de la langue au premier prompt » plus haut).

Mise en place (une fois) :

```powershell
$tools = 'C:\Users\Administrator\Documents\TeamsVoiceBot\tools'
New-Item -ItemType Directory -Force $tools | Out-Null

# 1) Piper (binaire Windows)
Invoke-WebRequest 'https://github.com/rhasspy/piper/releases/download/2023.11.14-2/piper_windows_amd64.zip' -OutFile "$env:TEMP\piper.zip"
Expand-Archive "$env:TEMP\piper.zip" -DestinationPath $tools -Force

# 2) Voix françaises et anglaises (tom et lessac : compatibles avec le binaire Piper Windows 2023.11.14-2)
New-Item -ItemType Directory -Force "$tools\voices" | Out-Null
foreach ($f in 'fr_FR-tom-medium.onnx','fr_FR-tom-medium.onnx.json') {
  Invoke-WebRequest "https://huggingface.co/rhasspy/piper-voices/resolve/main/fr/fr_FR/tom/medium/$f" -OutFile "$tools\voices\$f"
}
foreach ($f in 'en_US-lessac-medium.onnx','en_US-lessac-medium.onnx.json') {
  Invoke-WebRequest "https://huggingface.co/rhasspy/piper-voices/resolve/main/en/en_US/lessac/medium/$f" -OutFile "$tools\voices\$f"
}

# 3) Modèle Vosk français (grand modèle, ~2,4 Go) et modèle anglais léger
Invoke-WebRequest 'https://alphacephei.com/vosk/models/vosk-model-fr-0.22.zip' -OutFile "$env:TEMP\vosk-fr.zip"
Expand-Archive "$env:TEMP\vosk-fr.zip" -DestinationPath "$tools\vosk" -Force
Invoke-WebRequest 'https://alphacephei.com/vosk/models/vosk-model-small-en-us-0.15.zip' -OutFile "$env:TEMP\vosk-en.zip"
Expand-Archive "$env:TEMP\vosk-en.zip" -DestinationPath "$tools\vosk" -Force
```

Puis dans `.env` (ou variables machine) :

```dotenv
AppSettings__Mode=Keywords
AppSettings__SpeechProvider=Local
AppSettings__VoskModelPath=C:\Users\Administrator\Documents\TeamsVoiceBot\tools\vosk\vosk-model-fr-0.22
AppSettings__VoskEnglishModelPath=C:\Users\Administrator\Documents\TeamsVoiceBot\tools\vosk\vosk-model-small-en-us-0.15
AppSettings__PiperExePath=C:\Users\Administrator\Documents\TeamsVoiceBot\tools\piper\piper.exe
AppSettings__PiperVoicePath=C:\Users\Administrator\Documents\TeamsVoiceBot\tools\voices\fr_FR-tom-medium.onnx
AppSettings__PiperEnglishVoicePath=C:\Users\Administrator\Documents\TeamsVoiceBot\tools\voices\en_US-lessac-medium.onnx
AppSettings__AskLanguageOnFirstPrompt=true
AppSettings__GreetingText="Je suis l'assistant vocal de la société Actisse. Pour continuer en français, dites français. To continue in English, say English."
```

Le dossier `tools/` n'est pas versionné (binaires trop volumineux) : il se recrée avec les commandes ci-dessus sur chaque machine.

### 4.3 Exemples LLM (mode `Assistant`)

| Fournisseur | `LlmEndpoint` | `LlmApiKeyHeader` | `LlmModel` |
| --- | --- | --- | --- |
| OpenAI | `https://api.openai.com/v1/chat/completions` | `Authorization` | ex. `gpt-4o-mini` |
| Azure OpenAI (API v1 compatible OpenAI) | `https://<ressource>.openai.azure.com/openai/v1/chat/completions` | `api-key` | nom du déploiement |
| Azure AI Foundry / autre compatible | URL Chat Completions du fournisseur | `Authorization` (ou selon le fournisseur) | nom du modèle |

---

## 5. Réseau, DNS et certificat

Un bot Real-time Media **doit être joignable directement depuis Internet** :

- **Signalisations** : `https://<ServiceDnsName>/api/calling*` → TCP 443 vers le serveur (Kestrel écoute en interne sur `BotCallingInternalPort`, 9442 par défaut).
- **Média** : UDP 8445 (et TCP 8445 pour le plan de contrôle média) → `MediaInternalPort` (8445 par défaut), annoncé aux services Teams via `MediaDnsName` / `MediaInstanceExternalPort`.
- **Sorties** : TCP 443 vers `login.microsoftonline.com`, `graph.microsoft.com`, `*.teams.microsoft.com`, `*.skype.com`, Speech/LLM ; UDP vers les services média Teams (voir les plages Office 365).
- **Certificat** : certificat de CA publique (pas auto-signé) dont le ou les noms couvrent `ServiceDnsName` et `MediaDnsName`, avec clé privée, importé dans `LocalMachine\My`. Le certificat doit être renouvelé avant expiration (et l'empreinte mise à jour si elle change).
- **Adresse IP** : le serveur doit être joignable sur une IP publique (IP publique dédiée à la VM Azure, NAT 1:1 ou redirections de ports). Le média temps réel ne fonctionne pas derrière un simple reverse proxy HTTP.

État constaté sur ce serveur : IP privée `192.168.55.115/24`, IP publique de sortie `90.46.25.150`. Les redirections suivantes sont configurées sur la box/le routeur du site :

| Redirection | Protocole | Port externe | Port interne |
| --- | --- | --- | --- |
| Signalisation HTTPS | TCP | 9442 | 9442 |
| Média | UDP | 8445 | 8445 |
| Média (plan de contrôle) | TCP | 8445 | 8445 |

Dans cette configuration, la signalisation est exposée directement sur le port public **9442** :
renseignez donc `AppSettings__BotInstanceExternalPort=9442` (et non 443) et `AppSettings__MediaInstanceExternalPort=8445`,
`MediaDnsName` pouvant être identique à `ServiceDnsName`. Le port 443 n'est utilisé que temporairement, pendant la
génération du certificat (selon la méthode de validation de l'autorité : HTTP-01 utilise le port 80, TLS-ALPN-01 le 443,
DNS-01 aucun port). Créez aussi un enregistrement DNS `A` `bot.contoso.com` → `90.46.25.150` (ou l'IP publique réelle
si elle diffère / change), et autorisez les ports dans le pare-feu Windows (règles entrantes TCP 9442, TCP 8445, UDP 8445).

### 5.1 Développement local avec ngrok (option la plus simple pour un premier test)

1. Créez un compte ngrok et récupérez votre authtoken.
2. Préparez un domaine (ex. `example.com`) avec un certificat TLS valide (idéalement wildcard `*.example.com`) installé dans `LocalMachine\My`.
3. Créez les CNAME : `bot.example.com` → votre domaine ngrok (tunnel HTTP) et `tcp.example.com` → `N.tcp.ngrok.io` (tunnel TCP média).
4. Configuration ngrok : voir `scripts/ngrok.example.yml` (`http` 9442 + `tcp` 8445), puis `ngrok start --all --config ngrok.yml`.
5. Renseignez `.env` :

```dotenv
AppSettings__ServiceDnsName=bot.example.com
AppSettings__MediaDnsName=tcp.example.com
AppSettings__CertificateThumbprint=<empreinte du certificat>
AppSettings__MediaInstanceExternalPort=<port distant du tunnel TCP, ex. 12332>
AppSettings__UseLocalDevSettings=true
```

6. Lancez `dotnet run --project src/TeamsVoiceBot`. Le bot écoute alors en HTTP sur `http://+:9442` (TLS terminé par ngrok) et Swagger est disponible sur `http://localhost:9442/swagger`.

> Limites ngrok : les URL publiques du compte gratuit changent à chaque redémarrage ; le plan gratuit ne fournit pas de chiffrement de bout en bout ; un domaine + certificat valides restent nécessaires pour le flux média. Pour un test durable, préférez les redirections de ports/NAT si vous disposez d'une IP publique dédiée.

---

## 6. Lancer, tester et publier

### 6.1 Compilation et tests

```powershell
dotnet build TeamsVoiceBot.slnx -c Release
dotnet test tests\TeamsVoiceBot.Tests\TeamsVoiceBot.Tests.csproj -c Release
```

### 6.2 Développement local

```powershell
Copy-Item src\TeamsVoiceBot\.env.example src\TeamsVoiceBot\.env
# renseigner src\TeamsVoiceBot\.env
dotnet run --project src\TeamsVoiceBot
```

### 6.3 Service Windows

```powershell
# Console PowerShell administrateur, depuis la racine du dépôt :
.\scripts\install-service.ps1 -StartService
```

Le script publie en Release dans `C:\Program Files\TeamsVoiceBot`, crée le service `TeamsVoiceBot`
(démarrage automatique, relance en cas d'arrêt anormal) puis le démarre. Sans `-StartService`, il faut
d'abord configurer les variables machine/`appsettings.json`, puis `Start-Service TeamsVoiceBot`.
Journaux : **Observateur d'événements → Journaux Windows → Application**, source `TeamsVoiceBot`, et surtout le **journal fichier quotidien** `C:\ProgramData\TeamsVoiceBot\logs\bot-AAAAMMJJ.log` (ou `AppSettings__LogDirectory`).

> **Service Windows et configuration** : contrairement au mode console/développement, le service ne lit pas le fichier `.env` ; il utilise les variables d'environnement **machine** `AppSettings__*` (ou `appsettings.json` du dossier d'installation). Après chaque modification du `.env`, synchronisez-les et redémarrez le service :
>
> ```powershell
> .\scripts\sync-env-to-machine.ps1 -RestartService
> ```
>
> Au démarrage, le service répond à `/health` en quelques secondes, puis préchauffe les moteurs vocaux en arrière-plan (chargement du modèle Vosk et pré-génération du message d'accueil : **environ 2 à 3 minutes** avec le grand modèle Vosk sur ce serveur) avant que la voix ne soit pleinement disponible.

Publication manuelle équivalente :

```powershell
# -r win-x64 --self-contained false : uniquement les binaires natifs Windows x64 (~120 Mo) ;
# le runtime .NET 10 (ASP.NET Core) doit être installé sur la machine (c'est le cas ici).
dotnet publish src\TeamsVoiceBot\TeamsVoiceBot.csproj -c Release -r win-x64 --self-contained false -o "C:\Program Files\TeamsVoiceBot"
sc.exe create TeamsVoiceBot binPath= "`"C:\Program Files\TeamsVoiceBot\TeamsVoiceBot.exe`"" start= auto
Start-Service TeamsVoiceBot
```

> Sans `-r win-x64`, la publication embarque les bibliothèques natives de toutes les plateformes du kit Speech (~340 Mo).

---

## 7. API HTTP

| Méthode | Route | Auth | Description |
| --- | --- | --- | --- |
| `GET` | `/health` | aucune | État : `{ status, mode, activeCalls, localDev, serverTimeUtc }`. |
| `POST` | `/api/calls` (alias `/joinCall`) | `X-Api-Key` si `AdminApiKey` définie | Fait rejoindre une réunion Teams au bot. Corps : `{ "joinUrl": "...", "tenantId": "...", "displayName": "..." }`. |
| `GET` | `/api/calls` | idem | Liste des appels en cours (`callId`, `threadId`, `state`, `participants`). |
| `DELETE` | `/api/calls/{id}` | idem | Met fin à l'appel (`id` = `callId` retourné par le POST, ou `threadId`). |
| `POST` | `/api/calling` | jeton validé par le SDK | Webhook « calling » (appels entrants). |
| `POST` | `/api/calling/notification` | jeton validé par le SDK | Notifications d'appel (URL de notification). |

Exemple :

```powershell
$headers = @{ 'X-Api-Key' = 'votre-cle-admin' }

# URL longue : tenantId facultatif ; URL courte /meet/<id> : tenantId obligatoire
$body = @{
    joinUrl  = 'https://teams.microsoft.com/meet/123456789012?p=xxxx'
    tenantId = 'xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx'
} | ConvertTo-Json

$call = Invoke-RestMethod -Method Post -Uri 'https://bot.contoso.com/api/calls' -Headers $headers -ContentType 'application/json' -Body $body
$call            # callId, scenarioId, threadId, port

Invoke-RestMethod -Method Get -Uri 'https://bot.contoso.com/api/calls' -Headers $headers
Invoke-RestMethod -Method Delete -Uri "https://bot.contoso.com/api/calls/$($call.callId)" -Headers $headers
```

Notes :

- Codes de retour : `200` (participant créé), `400` (URL/tenant invalides), `401` (clé API), `409` (réunion déjà rejointe), `500` (erreur Graph/Teams, détail dans les journaux).
- Sans `displayName`, le bot rejoint avec l'identité de l'application (accès direct si les permissions applicatives sont accordées et l'organisateur dans le tenant). Avec `displayName`, il rejoint en invité anonyme : il peut rester dans le **lobby** jusqu'à ce qu'un organisateur l'admette.
- `threadId` n'est pas toujours connu immédiatement (URL courte) : utilisez `callId`.
- Les webhooks `/api/calling*` ne doivent **pas** être protégés par `X-Api-Key` : le SDK valide lui-même les jetons entrants et répond `401` avec `WWW-Authenticate` sinon.

---

## 8. Dépannage

| Symptôme | Cause probable / solution |
| --- | --- |
| `DllNotFoundException: Unable to load DLL 'NativeMedia'` | La référence directe à `Microsoft.Skype.Bots.Media` manque ou les binaires natifs n'ont pas été copiés. Ils doivent être présents à côté de l'exécutable (`NativeMedia.dll`, `RtmCodecs.dll`, `skypert.dll`, dossier `models/`). |
| `Configuration invalide ...` au démarrage | Une ou plusieurs variables `AppSettings__*` sont manquantes ou invalides : lire la liste affichée. |
| `Aucun certificat avec l'empreinte ... trouvé dans LocalMachine\My` | Importer le PFX (avec clé privée) dans le magasin ordinateur local → Personnel → Certificats, vérifier l'empreinte, ou utiliser `UseLocalDevSettings=true` avec ngrok. |
| `Le certificat ... ne contient pas de clé privée accessible` | Réimporter le PFX avec clé privée ou donner au compte du service les droits sur la clé (certificat → Toutes les tâches → Gérer les clés privées). |
| `401` sur `POST /api/calling/notification` | Normal sans jeton : c'est la validation du SDK. Un vrai appel Teams envoie un jeton valide. Si Teams reçoit `401`, vérifier `AadAppId` (audience), l'URL de notification et l'horloge du serveur. |
| `Impossible de rejoindre la réunion` / `Unexpected exception ... authenticating request` | `AadAppId`/`AadAppSecret` incorrects, secret expiré, ou consentement administrateur manquant. |
| Le bot rejoint mais aucun son n'est entendu | Le bot est dans le lobby ; le participant est en sourdine ; mode `SpeechEcho`/`Assistant` sans clé Speech valide ; pare-feu bloquant UDP 8445 ; `MediaDnsName`/port média non mappé. |
| Le bot ne reçoit pas l'audio | Vérifier `MediaDnsName`, `MediaInstanceExternalPort`, les redirections UDP/TCP 8445 et que le certificat correspond au nom média. |
| Logs trop verbeux du Media Platform | Déjà filtrés par défaut (`TeamsVoiceBot.Bot.BotMediaLogger` = `Warning` dans `appsettings.json`, ou variables `Logging__LogLevel__TeamsVoiceBot.Bot.BotMediaLogger=Warning`). |
| Le service ne démarre pas | Consulter l'Observateur d'événements (source `TeamsVoiceBot`) ; lancer l'exécutable en console pour voir la sortie ; vérifier que les variables machine ont été définies **avant** le démarrage du service. |
| Plus aucun appel ne fonctionne après quelques mois | La documentation Microsoft impose d'utiliser une version de `Microsoft.Graph.Communications.Calls.Media` de moins de 3 mois : mettez à jour le package et `Microsoft.Skype.Bots.Media` (même version que celle référencée par Calls.Media) puis republiez. |

---

## 9. Sécurité, conformité et limites

- Définissez **toujours** `AdminApiKey` en production et n'exposez pas Swagger (activé uniquement en `Development`).
- Ne publiez jamais `.env` ni `appsettings.json` contenant des secrets dans un dépôt ; utilisez les variables machine ou un coffre-fort (Key Vault, variables secrètes CI).
- L'audio n'est ni enregistré ni archivé par ce projet : il est traité en mémoire (écho ou STT/TTS). L'utilisation de `Microsoft.Graph.Communications.Calls.Media` pour enregistrer ou conserver le contenu des appels est soumise aux conditions de Microsoft (voir la documentation du package).
- La plateforme Real-time Media est en préversion et le SDK évolue fréquemment ; surveillez les notes de version de `Microsoft.Graph.Communications.Calls.Media`.
- Un bot vocal qui rejoint automatiquement des réunions doit respecter la réglementation applicable (information des participants, RGPD, enregistrement des consentements le cas échéant).

---

## 10. Gestion des versions

TeamsVoiceBot suit le versionnage sémantique **SemVer** `MAJOR.MINEUR.CORRECTIF` :

| Composante | Quand l'incrémenter | Exemples |
| --- | --- | --- |
| `MAJOR` | changement incompatible (API, configuration, comportement) | refonte des modes, changement de format de `.env` |
| `MINEUR` | nouvelle fonctionnalité compatible | nouveau mode, nouveau mot-clé, nouvel outil de supervision |
| `CORRECTIF` | correction de bug sans changement de fonctionnalité | latence, audio, arrêt du service |

La version est définie à un seul endroit : `src/TeamsVoiceBot/TeamsVoiceBot.csproj`
(`Version`, `AssemblyVersion`, `FileVersion`, `InformationalVersion`). Elle est ensuite visible dans :

- `GET /health` → champ `"version": "1.0.0"` ;
- les journaux au démarrage (`TeamsVoiceBot version 1.0.0 démarrage...` et `Initialisation du bot v1.0.0`) ;
- les tags GitHub `vX.Y.Z` et les releases associées ;
- `CHANGELOG.md`.

### Publier une nouvelle version

1. Rédigez la section `## [X.Y.Z] - AAAA-MM-JJ` en haut de `CHANGELOG.md`.
2. Lancez, depuis la racine du dépôt :

```powershell
.\scripts\release.ps1 -Version 1.1.0
```

Le script met à jour le `.csproj`, exécute les tests, crée le commit `chore(release): v1.1.0`, pose le tag annoté `v1.1.0`, pousse `main` et le tag sur GitHub, puis crée la release GitHub avec les notes extraites du `CHANGELOG.md`.

3. Redéployez le service sur le serveur :

```powershell
.\scripts\install-service.ps1 -StartService
```

(ou `.\scripts\sync-env-to-machine.ps1 -RestartService` si seul le `.env` a changé).

---

## 11. Références

- Dépôt d'exemples : <https://github.com/microsoftgraph/microsoft-graph-comms-samples> (exemple utilisé : `Samples/PublicSamples/EchoBot`)
- Documentation SDK Graph Communications : <https://microsoftgraph.github.io/microsoft-graph-comms-samples/docs/>
- Real-time Media Platform (concepts) : <https://learn.microsoft.com/microsoftteams/platform/bots/calls-and-meetings/real-time-media-concepts>
- Exigences des bots média hébergés par l'application : <https://learn.microsoft.com/microsoftteams/platform/bots/calls-and-meetings/requirements-considerations-application-hosted-media-bots>
- Paquet NuGet : <https://www.nuget.org/packages/Microsoft.Graph.Communications.Calls.Media>
