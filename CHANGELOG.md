# Journal des versions (CHANGELOG)

Toutes les versions notables de TeamsVoiceBot sont documentées ici.
Format : [SemVer](https://semver.org/lang/fr/) (`MAJOR.MINEUR.CORRECTIF`). Voir la section « Gestion des versions » du README.

## [1.0.0] - 2026-12-24

Première version stabilisée, déployée en service Windows.

### Ajouté

- Bot vocal Teams basé sur Microsoft Graph Real-time Media (C# / .NET 10) : participation aux réunions via `POST /api/calls`, réponse aux appels entrants, gestion des doublons de participation et KeepAlive des appels.
- Modes de fonctionnement : `Echo` (écho audio brut), `SpeechEcho` (répétition), `Assistant` (LLM compatible OpenAI), `Keywords` (détection d'intentions).
- Mode `Keywords` : détection par racines dans une phrase naturelle (`alarm*` → alarmes, `trunk*`/`tronc*` → trunks, `histor*`/`log`/`logs` → historique) avec confirmation vocale.
- Moteurs vocaux interchangeables : Azure AI Speech ou 100 % local open source (Vosk grand modèle français + Piper, voix `fr_FR-tom-medium`).
- Optimisations de latence : processus Piper partagé et persistant, message d'accueil pré-généré au démarrage, fenêtre de fin d'énoncé réglable (`VoskEndOfSpeechSilenceMs`), lecture TTS en flux optionnelle (`StreamTtsAudio`).
- Service Windows : installation/mise à jour (`scripts/install-service.ps1`), synchronisation `.env` → variables machine (`scripts/sync-env-to-machine.ps1`), arrêt propre, relance automatique.
- Journal fichier quotidien `%ProgramData%\TeamsVoiceBot\logs\bot-AAAAMMJJ.log`, en complément du journal des événements Windows (source `TeamsVoiceBot`).
- API d'administration protégée par `X-Api-Key` (`/api/calls`), supervision `/health` (inclut la version), Swagger en développement.
- Tests automatisés xUnit : configuration, URL Teams, LLM, mots-clés, rééchantillonnage audio en flux, chaîne vocale locale Piper → Vosk.
- Documentation complète (`README.md`) : Azure Bot / Entra ID, réseau et certificat, configuration, service Windows, dépannage.

### Corrigé

- Rééchantillonnage 44,1 kHz → 16 kHz de la synthèse vocale (voix lente et inaudible).
- Fin de phrase Piper basée sur le marqueur déterministe `Real-time factor` (audio tronqué sous charge).
- Ports d'écoute HTTPS distincts (`BotInternalPort` / `BotCallingInternalPort`).
- Arrêt du service sans `ObjectDisposedException` (terminaison des appels avant libération du client Graph).

### Sécurité

- Aucun secret versionné (`.env`, certificats `.pem`/`.pfx`, dossier `tools/` exclus par `.gitignore`).
- Certificat TLS RSA Let's Encrypt (émis et renouvelé avec simple-acme / win-acme).
