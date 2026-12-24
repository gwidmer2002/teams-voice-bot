# Journal des versions (CHANGELOG)

Toutes les versions notables de TeamsVoiceBot sont documentées ici.
Format : [SemVer](https://semver.org/lang/fr/) (`MAJOR.MINEUR.CORRECTIF`). Voir la section « Gestion des versions » du README.

## [1.1.1] - 2026-12-24

### Corrigé

- Préchargement du modèle de reconnaissance de la langue principale au démarrage (le grand modèle Vosk français n'était plus préchauffé depuis l'ajout de la sélection de langue, ce qui aurait imposé une attente de 1 à 2 minutes au premier appel).

## [1.1.0] - 2026-12-24

### Ajouté

- **Version anglaise** : reconnaissance vocale anglaise (Vosk `vosk-model-small-en-us-0.15`), voix Piper anglaise (`en_US-lessac-medium`) et réponses en anglais en mode `Keywords` (alarms, trunks, history/logs) comme en mode `Assistant` (consigne « Always answer in English. »).
- **Choix de la langue au premier prompt** (`AskLanguageOnFirstPrompt`, actif par défaut) : le message d'accueil demande la langue ; le bot écoute simultanément les modèles français et anglais, puis bascule pour tout l'appel (reconnaissance, réponses, voix) dans la langue choisie (« français »/« French » ou « English »/« anglais »). Préchargement des moteurs des deux langues au démarrage.
- Nouvelles options : `VoskEnglishModelPath`, `PiperEnglishVoicePath`, `SpeechVoiceNameEnglish`, `AskLanguageOnFirstPrompt`.

### Modifié

- Message d'accueil français : « Je suis l'assistant vocal de la société **Actisse** » (graphie volontaire pour que le S final soit prononcé par la synthèse vocale) suivi de la demande de langue.
- Les processus Piper persistants sont désormais gérés par voix : les voix française et anglaise peuvent coexister sans redémarrage.

### Corrigé

- Analyse des tests historiques : tous les appels `IConversationService.RespondAsync` reçoivent explicitement la langue de la conversation.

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
