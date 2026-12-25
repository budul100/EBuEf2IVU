# EBuEf2IVU

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

EBuEf2IVU überträgt Daten aus dem Eisenbahnbetriebs- und Experimentierfeld EBuEf (MySQL-Datenbank, MQTT- und Multicast-Meldungen) über die WCF-Schnittstellen in ein IVU-System. Die Anwendung läuft als Docker-Image, aus dem drei Worker gestartet werden:

| Worker | Aufgabe |
| --- | --- |
| `crew` | Crew-Daten (CrewChecker) |
| `path` | Übertragung der Zugläufe (Message2TrainRunConverter, TrainPathSender) |
| `vehicle` | Übertragung der Echtzeitdaten (Message2LegConverter, RealtimeSender) |

Alle Worker laufen im selben Image (`ebuef2ivu`), der Worker wird über die Umgebungsvariable `EBUEF2IVU_SERVICE` gewählt.

## Voraussetzungen

| Komponente | Version | Zweck |
| --- | --- | --- |
| .NET SDK | 10.0.100 oder neuer (siehe `global.json`) | Build und Tests |
| Visual Studio | 2026 (optional) | Entwicklung |
| Docker Desktop | aktuell | Images bauen und ausführen |
| Windows PowerShell | 5.1 oder neuer | Build-Skript |
| MySQL-Zugang zur EBuEf-Datenbank | | Laufzeit und Datenbanktests |

## Installation

```powershell
git clone <repository-url>
cd EBuEf2IVU
dotnet --version
docker --version
```

Registry-Login, nur für `-Push` erforderlich:

```powershell
docker login git.tu-berlin.de:5000
```

## Konfiguration

Die Einstellungen liegen in `Shareds\Host\Settings` und werden pro Worker geladen:

| Datei | Verwendung |
| --- | --- |
| `settings.<worker>.docker.xml` | Betrieb im Container |
| `settings.<worker>.local.xml` | lokale Entwicklung |

Welche Datei geladen wird, bestimmt `EBUEF2IVU_SETTINGS`, der Worker kommt aus `EBUEF2IVU_SERVICE`. Der Settings-Ordner wird im Container als Volume (`:ro`) eingehängt. Die Settings-Dateien enthalten keine Passwörter.

### Zugangsdaten

Die Zugangsdaten werden über Umgebungsvariablen gesetzt, sie haben Vorrang vor den Werten der Settings-Dateien:

| Variable im Container | Inhalt | Variable in `.env` |
| --- | --- | --- |
| `MYSQL_STD_USER` | Datenbankbenutzer (optional) | `MYSQL_STD_USER` |
| `MYSQL_STD_PASSWORD` | Datenbankpasswort | `MYSQL_STD_PASSWORD` |
| `IVU_APPSERVER_USER` | IVU-Benutzer (optional) | `IVU_<WORKER>_USER` |
| `IVU_APPSERVER_PASSWORD` | IVU-Passwort | `IVU_<WORKER>_PASSWORD` |

`<WORKER>` ist `CREW`, `PATH` oder `VEHICLE`. Für Docker Compose `.env.example` nach `.env` kopieren und ausfüllen. Der Service-Test von `Build.ps1` liest `.env` nicht. Er übernimmt `MYSQL_STD_*` und `IVU_<WORKER>_*` aus der Umgebung der PowerShell-Sitzung, fehlende Werte aus den User Secrets. `dotnet test` liest die Variablen mit den Container-Namen aus der Umgebung, die Datenbanktests zusätzlich die User Secrets (siehe unten).

Lokal (Visual Studio, `dotnet run`) eignen sich User Secrets des Projekts `Host` ("Benutzergeheimnisse verwalten"). Sie überschreiben die Settings-Datei, Umgebungsvariablen haben weiterhin Vorrang:

```json
{
  "EBuEfDBConnector:ConnectionString": "SERVER=db.ebuef;PORT=3306;DATABASE=ebuef_fahrplan;UID=ebuef2ivucore;PASSWORD=<password>;SslMode=none;",
  "CrewChecker:Password": "<password>",
  "TrainPathSender:Password": "<password>",
  "RealtimeSender:Password": "<password>"
}
```

Sind zusätzlich `MYSQL_STD_HOST` und `MYSQL_STD_DBNAME` sowie Benutzer und Passwort gesetzt, wird der Connection-String vollständig aus den vier Variablen gebildet.

## Verwendung

### Starten

```powershell
docker compose up -d
```

`docker-compose.yml` startet die Worker `crew`, `path` und `vehicle`, `docker-compose.prod.yml` überschreibt das Image für den Betrieb mit dem Image aus der Registry:

```powershell
docker compose -f docker-compose.yml -f docker-compose.prod.yml up -d
```

### Build-Skript

`Build.ps1` im Repo-Root (Aufruf auch über `Build.bat`, Parameter werden durchgereicht) baut die Solution, erzeugt die Docker-Images und erhöht die Version in `Shareds\Host\Host.csproj`.

```powershell
# Standard-Build mit Build-Increment
.\Build.ps1

# Release mit Minor-Update, Push und Compose-Update
.\Build.ps1 -VersionBump minor -Push -UpdateCompose

# Entwicklungs-Build ohne Versionsänderung
.\Build.ps1 -VersionBump none -Tag dev

# Offline-Export als TAR
.\Build.ps1 -CreateTar

# Aufruf über den Wrapper
Build.bat -VersionBump none
```

| Parameter | Standard | Beschreibung |
| --- | --- | --- |
| `-Services` | `crew, path, vehicle` | Worker, die getestet werden |
| `-VersionBump` | `build` | `minor` (`3.0.5` → `3.1.0`), `build` (`3.0.5` → `3.0.6`) oder `none` |
| `-Push` | aus | Push in die Registry |
| `-CreateTar` | aus | TAR für Offline-Deployments, nicht mit `-MultiPlatform` |
| `-Tag` | `latest` | Image-Tag, wird bei Versionserhöhung überschrieben |
| `-Registry` | `git.tu-berlin.de:5000/ebuef/ebueftools` | Registry-URL |
| `-ProjectName` | `ebuef2ivu` | Image-Name |
| `-OutputDir` | `%USERPROFILE%\Dropbox\Public\EBuEf` | Ausgabeordner für das TAR |
| `-MultiPlatform` | aus | Build für AMD64 und ARM64, benötigt Docker Buildx |
| `-UpdateCompose` | aus | Image-Tag in `docker-compose.yml` aktualisieren |

Das Skript liest und schreibt `<Version>` in `Shareds\Host\Host.csproj`. Die Version muss dort als Literal `x.y.z` in der einzigen `PropertyGroup` stehen.

## Migration von 2.x auf 3.0

| Änderung | Auswirkung |
| --- | --- |
| Zielframework nur noch `net10.0` | Build benötigt das .NET 10 SDK, die Images basieren auf `mcr.microsoft.com/dotnet/runtime:10.0` (Ubuntu) |
| Datenbank-Provider `Microting.EntityFrameworkCore.MySql` statt `Pomelo.EntityFrameworkCore.MySql` | Pomelo unterstützt EF Core 10 nicht, die Konfiguration bleibt unverändert |
| Zentrale Paketversionen | Versionen stehen in `Directory.Packages.props`, nicht mehr in den csproj-Dateien |
| `.slnx` statt `.sln` | `EBuEf2IVU.slnx` in Visual Studio 2026 öffnen |
| Compose-Image | `ebuef2ivu:3.0.0` |

Die Umstellung auf .NET 10 ändert die Settings-Dateien und Umgebungsvariablen nicht. Passwörter müssen inzwischen über Umgebungsvariablen gesetzt werden, siehe [Zugangsdaten](#zugangsdaten).

## Build und Test

```powershell
dotnet build EBuEf2IVU.slnx
dotnet test --solution EBuEf2IVU.slnx
```

Die Tests laufen mit xUnit v3 auf Microsoft.Testing.Platform (Runner in `global.json`). Tests mit Datenbank oder MQTT-Broker lesen ihre Einstellungen aus der jeweiligen `Tests.xml` im Testprojekt. Das Datenbankpasswort kommt aus den User Secrets des Projekts `Host` (`EBuEfDBConnector:ConnectionString`) oder aus `MYSQL_STD_PASSWORD`, ohne Passwort werden die Datenbanktests übersprungen.
Tests, die eine laufende Fahrplan-Session in der Test-Datenbank voraussetzen (Status in Vorbereitung, laufend oder pausiert), werden übersprungen, wenn keine vorhanden ist.

## License

MIT, siehe [LICENSE](LICENSE).
