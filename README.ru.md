# firebird-dump-schema

**Русский** | [English](README.md)

[![Latest release](https://img.shields.io/github/v/release/deliciousNesquik/firebird-dump-schema?sort=semver)](https://github.com/deliciousNesquik/firebird-dump-schema/releases)
[![CI](https://github.com/deliciousNesquik/firebird-dump-schema/actions/workflows/ci.yml/badge.svg)](https://github.com/deliciousNesquik/firebird-dump-schema/actions/workflows/ci.yml)
[![Downloads](https://img.shields.io/github/downloads/deliciousNesquik/firebird-dump-schema/total)](https://github.com/deliciousNesquik/firebird-dump-schema/releases)
[![Platforms](https://img.shields.io/badge/platforms-Linux%20%7C%20macOS%20%7C%20Windows-blue)](#установка)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE.md)
[![standard-readme compliant](https://img.shields.io/badge/readme%20style-standard-brightgreen.svg?style=flat-square)](https://github.com/RichardLitt/standard-readme)

Дамп схемы Firebird — один файл .sql на объект — детерминированный и атомарный.

**Нативный консольный инструмент на C# — `fb-dump` — читает живой каталог базы данных Firebird 3/4/5 и записывает схему в виде SQL: по одному файлу `.sql` на объект в дереве каталогов или один упорядоченный скрипт применения в stdout.**

fb-dump нативный и самодостаточный: .NET 10, публикуемый с NativeAOT, — один нативный исполняемый файл на ОС (`linux-x64`, `osx-arm64`, `win-x64`), без необходимости устанавливать рантайм .NET и без клиентской библиотеки Firebird на машине; сетевой протокол — managed-код ([`FirebirdSql.Data.FirebirdClient`](https://www.nuget.org/packages/FirebirdSql.Data.FirebirdClient)). Одна команда — два артефакта: без `--out` вся схема одним скриптом, порядок инструкций которого применим к пустой базе данных; с `--out` — дерево из одного файла `.sql` на объект плюс манифест `.fb-dump.toml` — для чтения, диффов, хранения в git и точечных обновлений.

Он полностью заменяет опубликованный инструмент Python 1.x: тот же набор команд, режимы, коды выхода, пресеты раскладки и формат манифеста. Результат канонический — детерминированный и самосогласованный между запусками 2.0, — но не побайтово идентичный 1.x ([ADR-0002](docs/adr/0002-no-parity-canonical-csharp.md)). Деревья, записанные 1.x, остаются читаемыми: первый дамп 2.0 по существующему дереву 1.x — это разовый полный дифф.

## Содержание

- [Безопасность](#безопасность)
- [Предыстория](#предыстория)
- [Установка](#установка)
  - [Готовые бинарные файлы](#готовые-бинарные-файлы)
  - [Сборка из исходников](#сборка-из-исходников)
- [Использование](#использование)
  - [CLI](#cli)
  - [Применение скрипта](#применение-скрипта)
- [Разработка](#разработка)
- [Сопровождающие](#сопровождающие)
- [Благодарности](#благодарности)
- [Участие](#участие)
- [Лицензия](#лицензия)

## Безопасность

fb-dump безопасен по построению:

- Каждая транзакция **только для чтения и NO WAIT** — fb-dump никогда не пишет в вашу базу данных и никогда не ждёт на блокировке.
- Полный дамп **всё-или-ничего**, если `--allow-partial` не говорит об обратном (код выхода остаётся `3`).
- Одна и та же база данных дампится в **одни и те же байты, каждый раз**.

Пароль берётся из `ISC_PASSWORD`; если она не задана, а ввод — интерактивный терминал, fb-dump спросит пароль с выключенным эхом. Он никогда не является параметром командной строки, поэтому не может утечь в историю shell или в списки процессов, а перенаправленный ввод ведёт себя ровно как раньше. Остальные настройки подключения также читают переменные окружения (`FB_DATABASE`, `ISC_USER`, `FB_ROLE`, `FB_CHARSET`, `FB_ISOLATION`); см. [Использование](#использование).

Каждый релиз содержит `SHA256SUMS.txt` по своим zip-архивам — проверяйте перед распаковкой. Бинарные файлы не подписаны Developer ID и не нотарифицированы (только локальная ad-hoc-подпись); см. [Установка](#установка).

## Предыстория

fb-dump начался как инструмент Python 1.x и был переписан на C#, чтобы дампить тот же каталог `RDB$` в SQL, который можно хранить в git: читаемые файлы по одному на объект, просматриваемые диффы, точечное обновление отдельных объектов.

Проектные решения и их обоснования живут в [записях об архитектурных решениях](docs/adr/): переписывание на C# ([ADR-0001](docs/adr/0001-csharp-rewrite.md)), канонический вместо побайтово идентичного результат ([ADR-0002](docs/adr/0002-no-parity-canonical-csharp.md)) и фаза DDL-триггеров ([ADR-0003](docs/adr/0003-ddl-trigger-phase-stays.md)). Термины, используемые в документации, коде и ADR, зафиксированы в [GLOSSARY.md](GLOSSARY.md).

[Сайт пользовательской документации](https://deliciousnesquik.github.io/firebird-dump-schema/) собирается из [docs/](docs/) с помощью Astro.

## Установка

### Готовые бинарные файлы

Готовые zip-архивы под каждый RID лежат на странице [**Releases**](https://github.com/deliciousNesquik/firebird-dump-schema/releases) — скачайте, распакуйте и запускайте. Клиентская библиотека Firebird не нужна.

| Файл | Платформа |
| :--- | :--- |
| `fb-dump-<version>-linux-x64.zip` | Linux x64 |
| `fb-dump-<version>-linux-arm64.zip` | Linux ARM64 |
| `fb-dump-<version>-osx-arm64.zip` | macOS Apple Silicon |
| `fb-dump-<version>-osx-x64.zip` | macOS Intel |
| `fb-dump-<version>-win-x64.zip` | Windows x64 |

Каждая платформа устанавливается одинаково: распаковать и запустить.

Версия в имени файла — это тег релиза без префикса `v`. Каждый релиз также содержит `SHA256SUMS.txt` по трём zip-архивам; проверяйте перед распаковкой:

```bash
sha256sum -c SHA256SUMS.txt      # Linux; on macOS: shasum -a 256 -c SHA256SUMS.txt
```

Бинарные файлы не подписаны Developer ID и не нотарифицированы — `codesign -dv` показывает локальную ad-hoc-подпись. В macOS Gatekeeper ставит скачанный zip на карантин и отклоняет первый запуск; после распаковки снимите атрибут карантина:

```bash
xattr -d com.apple.quarantine fb-dump
```

### Сборка из исходников

Требуется [.NET 10 SDK](https://dotnet.microsoft.com/download) плюс тулчейн NativeAOT для вашей ОС — инструменты командной строки Xcode на macOS, clang на Linux и рабочая нагрузка Visual Studio "Desktop development with C++" на Windows.

```bash
git clone https://github.com/deliciousNesquik/firebird-dump-schema.git
cd firebird-dump-schema

dotnet build                                                # 0 warnings required (TreatWarningsAsErrors)
dotnet test                                                 # the whole suite, runs serially
dotnet publish src/FirebirdDumpSchema -r osx-arm64 -p:PublishAot=true   # one native binary per RID
```

## Использование

`fb-dump` подключается к работающему серверу Firebird 3, 4 или 5, читает каталог и печатает скрипт применения в stdout — или записывает дерево, если задан `--out`:

```bash
# full dump: the apply script on stdout
fb-dump -d employee -u SYSDBA > schema.sql

# full dump: the tree (one .sql per object + the .fb-dump.toml manifest)
fb-dump -d employee -u SYSDBA -o schema/

# targeted refresh of one object inside an existing tree (uses the tree's own manifest)
fb-dump -d employee -u SYSDBA CUSTOMER -o schema/

# what the database holds, as "type<TAB>name", one object per line
fb-dump -d employee -u SYSDBA --list

# the effective layout as TOML — the starting point for your own
fb-dump -d employee -u SYSDBA --print-layout
```

Пароль берётся из `ISC_PASSWORD`; если она не задана, а ввод — интерактивный терминал, fb-dump спросит пароль с выключенным эхом. `--database`, `--user` и `--role` также читают переменные окружения `FB_DATABASE`, `ISC_USER` и `FB_ROLE`; `--charset` и `--isolation` также читают `FB_CHARSET` и `FB_ISOLATION`. Кодировки и изоляция задаются явными опциями: `--charset` (по умолчанию `UTF8`), `--fallback-charset` — перечитать коллекцию метаданных через второе подключение, когда основное не смогло её декодировать (унаследованные базы данных со смешанной кодировкой) — и `--isolation` (`read-committed` | `read-consistency` | `snapshot`; все только для чтения и никогда не ждут на блокировке).

### CLI

Набор команд — дословно из `fb-dump --help`:

```text
usage: fb-dump [-h] [--version] [-q | -v] [--config PATH] [-d DSN] [-u USER] [-r ROLE] [--charset CHARSET]
               [--isolation LEVEL] [--fallback-charset CHARSET] [-o DIR] [--layout PRESET|FILE]
               [--print-layout] [--allow-partial] [--force] [--type TYPE] [--include PATTERN]
               [--exclude PATTERN] [--list] [NAME ...]

Dump a Firebird database schema as one .sql file per object.

positional arguments:
  NAME                        object names to export; none = full dump

options:
  -h, --help                  show this help message and exit
  --version                   show the version and exit
  -q, --quiet                 errors only
  -v, --verbose               debug output

connection:
  --config PATH               the per-project config file (fb-dump.toml): connection
                              defaults for the run — database, user, role, charset,
                              isolation, fallback-charset, layout; found walking up
                              from the current directory when the flag is not given;
                              the password has no key there (ISC_PASSWORD, or the
                              prompt)
          database: alias, path or HOST:ALIAS_OR_PATH [env FB_DATABASE]
  -u, --user USER             user name [env ISC_USER]; the password comes from ISC_PASSWORD, or the echo-off prompt
  -r, --role ROLE             SQL role to connect with [env FB_ROLE]
  --charset CHARSET           connection character set [env FB_CHARSET, default UTF8]
  --isolation LEVEL           transaction isolation for reading the catalog: read-committed |
                              read-consistency | snapshot [env FB_ISOLATION, default
                              read-committed]; snapshot gives one consistent view of the schema,
                              read-consistency (Firebird 4+) gives it per collection. All are
                              read-only and never wait on a lock
  --fallback-charset CHARSET  re-read a metadata collection through a second connection with this
                              charset when the primary one fails to decode it (mixed-encoding legacy
                              databases)

output:
  -o, --out DIR               write the tree here instead of stdout
  --layout PRESET|FILE        directory layout: numbered, plain, flat or a TOML file [default
                              numbered]; a targeted export into an existing tree uses the tree's own
                              .fb-dump.toml, and an explicit --layout must match it
  --print-layout              print the effective layout as TOML (a starting point for your own) and
                              exit
  --allow-partial             full dump: produce the output (tree or script) even if some objects
                              could not be dumped
  --force                     full dump: replace a non-empty directory that has no .fb-dump.toml or
                              that contains foreign entries; targeted export: write into such a
                              directory

selection:
  --type TYPE                 object type for NAME, the filter of --list, or the type a full dump
                              narrows itself to: collation, domain, exception, external-function,
                              external_function, function, generator, index, package, proc,
                              procedure, role, sequence, table, trigger, udf, view
  --include PATTERN           keep only objects the pattern matches (repeatable): a shell glob over
                              the whole name, case-insensitive — *, ?, [a-z], [!a-z]; a
                              "type/PATTERN" prefix scopes the pattern to that type; exclude wins
  --exclude PATTERN           drop every object the pattern matches (repeatable); a pattern matching
                              nothing earns a warning
  --list                      print "type<TAB>name" for every object the selection keeps and exit

Without --out the SQL is printed to stdout. Diagnostics always go to stderr.
Exit codes: 0 success, 1 infrastructure failure, 2 usage error, 3 incomplete result.
```

Проект может нести свои настройки подключения в конфиг-файле `fb-dump.toml` — `database`, `user`, `role`, `charset`, `isolation`, `fallback-charset`, `layout` — который находится подъёмом от текущего каталога или задаётся через `--config`. Командная строка сильнее окружения, окружение сильнее файла; ключа для пароля в файле нет (файл, предназначенный для git, не должен его хранить), поэтому пароль остаётся в `ISC_PASSWORD` или в промпте.

```toml
# fb-dump.toml — коммитится рядом с деревом схемы
database  = "localhost/3050:employee"
user      = "SYSDBA"
isolation = "snapshot"
```

Выборка сужает полный дамп: `--include`/`--exclude` — glob-паттерны по именам объектов без учёта регистра, с `*`, `?` и классами `[a-z]`/`[!a-z]`, повторяемые с обеих сторон; exclude сильнее include, а префикс `тип/ПАТТЕРН` ограничивает паттерн одним типом. `--list` — пробный прогон: он печатает ровно то, что дампировала бы та же команда. Выборка, не оставившая ни одного объекта на базе с объектами, ничего не пишет и выходит с кодом 3 — фильтры дают представление схемы, а не готовый к применению скрипт.

Структуру дерева задаёт раскладка: пресет `numbered` (по умолчанию — `01_ROLES`, …, `13_TRIGGERS`), `plain`, `flat` или TOML-файл, переданный в `--layout`. Точечный экспорт в существующее дерево использует собственный `.fb-dump.toml` этого дерева, и явный `--layout` должен ему соответствовать.

Коды выхода:

| Код | Значение |
| :--- | :--- |
| `0` | успех |
| `1` | инфраструктурный сбой |
| `2` | ошибка использования |
| `3` | неполный результат (без `--allow-partial` один пропущенный объект отбрасывает полный дамп; с ним неполный результат записывается, а код выхода остаётся 3) |

### Применение скрипта

Скрипт написан для **пустой базы данных**. Порядок применения, концепция двух артефактов, семантика кода выхода 3 и известные ограничения описаны один раз — в [docs/applying-the-script.md](docs/applying-the-script.md), единственном источнике истины; этот README намеренно не повторяет их.

## Разработка

Команды:

```bash
dotnet build                                                            # 0 warnings required (TreatWarningsAsErrors)
dotnet test                                                             # the whole suite (Microsoft.Testing.Platform)
dotnet test -- --filter-class FirebirdDumpSchema.Tests.RenderTests      # one class; --filter-method and --filter-namespace likewise
dotnet publish src/FirebirdDumpSchema -r osx-arm64 -p:PublishAot=true   # the native binary for one RID; no diagnostic allowed
```

- **`tools/live-check`** — рецепт с приватным сервером: экземпляр Firebird 5.0.3 уровня пользователя на порту 30550 (в `/Library` ничего не записывается), две seed-базы данных и контроль живого каталога. См. [tools/live-check/README.md](tools/live-check/README.md).
- **Свидетельства паритета с 1.x** — дифференциальный стенд, подтверждавший результат 2.0 против оракула Python 1.x, выведен из эксплуатации с релизом; его таблица расхождений и закоммиченные отчёты живут на [теге v2.0.0](https://github.com/deliciousNesquik/firebird-dump-schema/tree/v2.0.0/tools/parity).

CI гоняет матрицу из трёх ОС (ubuntu-latest, macos-latest, windows-latest), которая собирается с нулём предупреждений, запускает полный последовательный набор тестов и публикует нативный бинарник NativeAOT для `linux-x64`, `osx-arm64` и `win-x64` на каждый push. В CI Firebird не запускается: офлайн-набор тестов никогда не открывает сокет и ведёт себя одинаково на всех трёх ОС, а живому контролю нужен приватный корневой каталог Firebird 5, поэтому он остаётся локальным рецептом.

## Сопровождающие

[@deliciousNesquik](https://github.com/deliciousNesquik).

## Благодарности

[Проекту Firebird](https://www.firebirdsql.org/) — за базу данных, каталог которой читает этот инструмент, и сопровождающим [`FirebirdSql.Data.FirebirdClient`](https://www.nuget.org/packages/FirebirdSql.Data.FirebirdClient) — managed-провайдеру сетевого протокола, через который подключается fb-dump.

## Участие

Issues и pull requests приветствуются — [откройте issue](https://github.com/deliciousNesquik/firebird-dump-schema/issues), чтобы задать вопрос или сообщить об ошибке. Для более крупных изменений сначала откройте issue, чтобы обсудить направление; [руководство по участию](CONTRIBUTING.md) описывает настройку окружения, правила, которым подчиняется код, и стиль коммитов, а [политика безопасности](SECURITY.md) объясняет, куда направлять сообщения об уязвимостях. Убедитесь, что решение собирается чисто и все тесты проходят (`dotnet test`). Перед участием прочитайте [Code of Conduct](CODE_OF_CONDUCT.md) — изменение не будет принято, если его правила нарушены.

## Лицензия

[MIT](LICENSE.md) © deliciousNesquik — можно свободно использовать, изменять и распространять, включая коммерческое использование, при условии, что уведомление об авторских правах прилагается.

Провайдер Firebird ADO.NET [`FirebirdSql.Data.FirebirdClient`](https://www.nuget.org/packages/FirebirdSql.Data.FirebirdClient), через который подключается fb-dump, лицензируется отдельно своим проектом под IDPL (Initial Developer's Public License, версия 1.0) — лицензией семейства Mozilla; лицензия этого репозитория его не покрывает.
