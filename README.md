**Official repository of [jiten.moe](https://jiten.moe):**

A free, open-source platform for Japanese immersion learners. Jiten offers detailed statistics for thousands of Japanese media such as character count and difficulty, pre-built anki decks, vocabulary lists, frequency lists, user coverage, and more.

# Credits
- [Sudachi.rs](https://github.com/WorksApplications/sudachi.rs) - Morphological analyzer (Apache 2.0)
- [Nazeka](https://github.com/wareya/nazeka) - Original deconjugation rules, deconjugator (Apache 2.0)
- [JL](https://github.com/rampaa/JL/tree/master) - Updated deconjugation rules, deconjugator port (Apache 2.0)
- [Ichiran](https://github.com/tshatrov/ichiran) - Parser tests (MIT)
- [JMDict](https://www.edrdg.org/wiki/index.php/JMdict-EDICT_Dictionary_Project) - Dictionary (CC BY-SA 4.0)
- [JMnedict](https://www.edrdg.org/wiki/index.php/JMnedict) - Names dictionary (CC BY-SA 4.0)
- [KANJIDIC](https://www.edrdg.org/wiki/KANJIDIC_Project.html) - Kanji dictionary (CC BY-SA 4.0)
- [JmdictFurigana](https://github.com/Doublevil/JmdictFurigana) - Furigana dictionary for JMDict (CC BY-SA 4.0, same as JMDict)
- [Lapis](https://github.com/donkuri/lapis) - Anki notetype (GPL-3.0)
- [Hatsuon](https://github.com/DJTB/hatsuon) - Pitch accent display (MIT)
- [FSRS.Core](https://github.com/TranPhucTien/FSRS.Core) - .NET FSRS Implementation (MIT)
- [Kanji Grid](https://github.com/Kuuuube/kanjigrid) - Kanji grouping data (Kanken, WaniKani, RTK, KLC) (AGPL-3.0)
- [JLPT Resources](https://www.tanos.co.uk/jlpt/) - JLPT kanji levels, unofficial (CC BY)
- [TheMoeWay](https://learnjapanese.moe) - TMW kanji ranks
- [KanjiVG](https://kanjivg.tagaini.net) - Kanji stroke order and component data (CC BY-SA 3.0)
- [fastText](https://fasttext.cc/docs/en/crawl-vectors.html) - Japanese word vectors by Grave et al. (2018), used in compressed form by the parser models and for similar decks ([CC BY-SA 3.0](https://creativecommons.org/licenses/by-sa/3.0/))

# License

The code is licensed under [Apache 2.0](./LICENSE). These files in `Shared/resources` contain data from the sources above and are licensed under [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/) instead:

- `wsd_model.bin` ([sources](./Shared/resources/wsd_model.SOURCES.md))
- `name_discovery_model.json` and `name_phonotactics.json` ([sources](./Shared/resources/name_discovery_model.SOURCES.md))
- `noun_verb_collocations.tsv`

# Installation

## System Requirements

- **Operating System:** Linux, macOS, or Windows (with Docker support)
- **CPU & Memory:** Minimum 2 CPU cores and 4GB of RAM recommended for development
- **Ports:** Ensure ports `8080` and `3001` are available for the API and web services respectively

## Prerequisites

Before you begin, make sure you have the following installed on your machine:

- **Docker:** [Download and install Docker](https://docs.docker.com/get-docker/)
- **Docker Compose:** [Download and install Docker Compose](https://docs.docker.com/compose/install/)
- **Git:** To clone the repository ([Download Git](https://git-scm.com/downloads))

For development instructions, go to [DEVELOPMENT.md](./DEVELOPMENT.md)

## Installation Steps - Frontend

### 1. Clone the Repository

Open your terminal and run the following command to clone the repository:

```bash
git clone https://github.com/Sirush/Jiten.git
cd Jiten
```

### 2. Configure Environment Variables

The project uses an environment file to set various configuration options for the services. Follow these steps:

1. Copy the provided `.env.example` file to a new file named `.env`:

   ```bash
   cp .env.example .env
   ```

2. Open the `.env` file in your favorite text editor and modify the variables as needed.

### 3. Start the Services

With Docker and Docker Compose installed and the environment variables configured, you can now start the application:

1. Open a terminal in the project root directory.
2. Run the following command to spin up the services:

   ```bash
   docker-compose up -d
   ```

   This command will:
   - Build and run the API and Web services using their respective Dockerfiles.
   - Pull and run the Postgres container.
   - Create and attach the required volumes.

## Installation Steps - CLI

_coming soon™_

## Services Overview

- **Postgres:**
  - Database for the project.

- **API:**
  - Built from the `Jiten.Api/Dockerfile`.
  - Exposes port `8080`.

- **Web:**
  - Nuxt frontend.
  - Built from the `Jiten.Web/Dockerfile`.
  - Exposes port `3001`.

## Additional Notes

- **Traefik Labels:**  
  The services are configured with Traefik labels for reverse proxying. Make sure your Traefik setup is compatible if you plan to use it for routing (e.g., the rules `Host(api.jiten.moe)` and `Host(jiten.moe)`).

- **Local Development:**  
  When developing locally, you might want to adjust URLs in the `.env` file to match your local environment (e.g., `API_BASE_URL=http://localhost:8080/api`).

- **Persistent Storage:**  
  The Docker Compose file defines persistent volumes (`postgres_data`, `uploads`, and `dictionaries`) to store data across container restarts.
- **Installing Pgroonga:**  
  To use the search function, you must install Pgroonga, a powerful full text search engine compatible with Japanese. Follow the instructions in the [Pgroonga documentation](https://pgroonga.github.io/install/) according to your platform, and then execute the following command to activate the extension in your database and create the index:
```sql
CREATE EXTENSION IF NOT EXISTS pgroonga;
CREATE INDEX "IX_Decks_Title_Pgroonga" ON jiten."Decks"
USING pgroonga ("OriginalTitle", "RomajiTitle", "EnglishTitle");
```

# Parser performance & cache
Activating the cache can offer an appreciable speedup at the cost of RAM

Here's 3 scenarios, on 75 decks totaling 42millions moji, all running on 8 threads:

- Word Cache & Deconjugator cache: 316303ms / 8 GB RAM / 8m moji/min
- Word Cache only: 324542ms / 3.7 GB RAM / 7.8m moji/min
- No Cache: 502354ms / 3 GB RAM / 5m moji/min

The best option is to have the word cache only, the deconjugator only offering ~3% more speed at a great cost of RAM
