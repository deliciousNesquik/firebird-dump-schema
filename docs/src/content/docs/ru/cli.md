---
title: Справочник по командам
description: Каждый режим и флаг fb-dump — значения по умолчанию, точные тексты отказов, коды выхода, переменные окружения.
---

`fb-dump` — одна команда с четырьмя режимами. На этой странице описан каждый параметр — его значение по умолчанию и точный текст отказа при каждом неправильном употреблении, приведённый дословно, поскольку ошибка использования — это документированное поведение, а не шум реализации. Что записывают режимы — предмет [главы о выводе](output/); почему инструмент ведёт себя именно так — предмет [главы о дизайне](design/).

## `fb-dump --help`, дословно

`fb-dump --help` (или `-h`) печатает этот текст в stdout и завершается с кодом 0:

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

Разделы ниже следуют собственной группировке справки: **`options`**, **`connection`**, **`output`**, **`selection`**, плюс позиционный `NAME`.

## Как разбирается командная строка

Парсер следует argparse из Python, которым пользовался инструмент 1.x, — существующие скрипты продолжают работать:

- длинный параметр принимает значение после пробела или после `=` (`--database employee`, `--database=employee`), а однозначный префикс его имени заменяет само имя (`--data` — это `--database`);
- короткие параметры объединяются в кластеры, сначала переключатели, последним — параметр со значением (`-qd employee` — это `-q -d employee`), и параметр со значением принимает его и в присоединённой форме (`-dDSN`, `-d=DSN`);
- токен, называющий параметр, никогда не принимается за имя объекта, как бы он ни выглядел, — поэтому значение может содержать пробел (`--database='x y'`);
- именами объектов считается первый непрерывный отрезок токенов, не являющихся параметрами, где бы он ни стоял; имя вне этого отрезка отклоняется (`unrecognized arguments: …`);
- первое `--` завершает параметры: всё, что за ним, читается как имена, а сам маркер отбрасывается;
- повторный параметр принимает последнее значение, а пустое значение считается отсутствием значения;
- ни один переключатель не принимает значение; `-h`/`--help` и `--version` завершают командную строку там, где стоят, — то, что после них, даже не читается.

Имена объектов сопоставляются без учёта регистра по очищенному имени (Firebird приводит идентификаторы без кавычек к верхнему регистру). Имя, существующее в нескольких категориях, совпадает в каждой из них, и fb-dump сообщает об этом один раз в stderr — `"LC_X" matched several categories: function, procedure` (иллюстративно: форма строки; ни один объект тестовой базы в действительности не носит одно имя в разных категориях). Имя, которому ничто не отвечает, — это `[WARNING]`, портящий код выхода, но всё, что совпало, всё равно записывается.

## Четыре режима

### 1. Полный дамп в stdout — скрипт применения

```bash
fb-dump -d employee -u SYSDBA > schema.sql
```

Вся схема одним SQL-документом в порядке применения: выполните его на пустой базе — и схема вернётся. В stderr (числа — от тестовой базы проекта, `livecheck`; для вашей базы они свои):

```text
[INFO] Connecting (read-committed, read-only, NO WAIT)...
[INFO] Reading the schema...
[INFO] Privileges on 72 object(s) not in the dump (system objects) were not written
[INFO] Done: 188 statement(s) printed as a script
```

Строка о привилегиях есть всегда в режиме скрипта: системные объекты тоже несут гранты, дамп их никогда не пишет, а строка говорит, сколько их оставлено.

### 2. Полный дамп в дерево — `--out`

```bash
fb-dump -d employee -u SYSDBA -o schema/
```

Один файл `.sql` на объект в нумерованных каталогах категорий, плюс `DATABASE.sql` и манифест `.fb-dump.toml`:

```text
[INFO] Privileges on 72 object(s) not in the dump (system objects) were not written
[INFO] Done: 75 file(s) written to schema/
```

Каталог заменяется целиком: непустой каталог, который fb-dump не записывал (нет `.fb-dump.toml` или есть посторонние записи вроде `.git/`), отклоняется с кодом 1, и ничего не трогается, если не передан `--force`. См. [главу о выводе](output/#дерево).

### 3. Точечный экспорт и обновление — `NAME …`

Укажите одно или несколько имён объектов — и будут дампиться только они. С `--out` это **обновление** дерева: собственный `.fb-dump.toml` дерева задаёт его раскладку, перезаписываются только файлы, чьи байты различаются, ничего не удаляется, манифест сохраняется. Повторный запуск той же команды ничего не меняет:

```bash
fb-dump -d employee -u SYSDBA LC_PARENT -o schema/
```

```text
[INFO] Connecting (read-committed, read-only, NO WAIT)...
[INFO] Reading the schema...
[INFO] Done: 0 file(s) written to schema/, 1 unchanged; 1 object(s), 0 skipped, 0 not found
```

`0 written, 1 unchanged` — файл на диске уже содержит нужные байты, и время его изменения не трогается. Без `--out` файлы объектов печатаются в stdout, каждый под заголовком `-- ===== path =====` — те же байты, которые держало бы дерево. У точечного экспорта нет `--allow-partial`: он записывает то, что нашёл, и завершается кодом 3, если имя не совпало ни с чем или объект был пропущен.

### 4. Список и раскладка — `--list`, `--print-layout`

```bash
fb-dump -d employee -u SYSDBA --list
```

```text
role	LC_ROLE1
role	LC_ROLE2
role	LC_USER2_ROLE
collation	LC_COLL
external_function	LC_UDF_ABS
```

По строке `type<TAB>name` на объект, в порядке дампа — категории в каноническом порядке, имена ординально внутри категории (внешние функции тестовой базы сортируются `LC_UDF_ABS`, `LC_UDF_ADD`, `LC_UDF_LOWER`). `--type TYPE` сужает список до одной категории, а паттерны `--include`/`--exclude` сужают его дальше — список является пробным прогоном дампа: он печатает ровно то, что дампировала бы та же команда. `--list` подключается к базе; `--print-layout` — нет:

```bash
fb-dump --print-layout
```

печатает действующую раскладку в TOML — формат манифеста дерева и отправную точку для собственного файла `--layout` — и завершается кодом 0 без подключения.

## Параметры

### Общие параметры

- **`-h`, `--help`** — показать текст использования и завершиться с кодом 0. Завершает командную строку там, где стоит: ничего после него не читается, даже правила комбинирования (`fb-dump --help --list NAME` всё равно просто печатает справку).
- **`--version`** — напечатать `fb-dump 2.0.0` и завершиться с кодом 0, по тому же правилу.
- **`-q`, `--quiet`** — только ошибки: строки `[INFO]` и `[WARNING]` подавляются. stdout несёт только данные, на любом уровне.
- **`-v`, `--verbose`** — отладочный вывод в stderr после обычных строк: итоговые настройки подключения, коллекции, перечитанные через резервную кодировку, трассировка неожиданного сбоя. Нельзя совмещать с `-q`; сообщение называет их в порядке задания (`-q -v` — первым, `-v -q` — вторым), код выхода 2 в любом случае:

  ```text
  [ERROR] --verbose cannot be used with --quiet
  [ERROR] --quiet cannot be used with --verbose
  ```

### Подключение

- **`-d`, `--database DSN`** — база для дампа: алиас, путь к файлу или `HOST:ALIAS_OR_PATH` (порт присоединяется к хосту как `HOST/PORT:ALIAS`). Также читается из `FB_DATABASE`. Если не задана ни там, ни там:

  ```text
  [ERROR] no database given: use --database or set FB_DATABASE
  ```

  код выхода 2.
- **`-u`, `--user USER`** — пользователь, под которым подключаться; также `ISC_USER`. Если не задан ни там, ни там, выполнение падает на шаге подключения (код выхода 1) ещё до контакта с сервером: если пользователь не указан, провайдер подключается с доверенной аутентификацией Windows, а этому пути нужна `secur32` — библиотека, существующая только в Windows. Отказ на любой другой машине:

  ```text
  [ERROR] DllNotFoundException: Unable to load shared library 'secur32' or one of its dependencies. …
  ```

  (дальше в строке — где загрузчик искал). Пользователь — флагом или переменной — и обычное подключение user/password работают.
- **`-r`, `--role ROLE`** — SQL-роль для подключения; также `FB_ROLE`.
- **`--charset CHARSET`** — кодировка подключения; также `FB_CHARSET`; по умолчанию `UTF8`. Значение нормализуется: окружающие пробелы и дефисы убираются, верхний регистр (`win-1251` — это `WIN1251`). Когда текст метаданных в ней не декодируется, выполнение падает с подсказкой, что делать:

  ```text
  [ERROR] Cannot decode metadata: …
  [ERROR] The database charset is probably not UTF8: pass --charset (e.g. WIN1251), or --fallback-charset for mixed-encoding metadata
  ```

  код выхода 1.
- **`--isolation LEVEL`** — уровень изоляции транзакции для чтения каталога; также `FB_ISOLATION`; по умолчанию `read-committed`. Один из `read-committed`, `read-consistency`, `snapshot` — все только для чтения и NO WAIT (никогда не блокируются на чужой блокировке и никогда не блокируют пишущего). `snapshot` видит схему как один согласованный момент; `read-consistency` (Firebird 4+) — по коллекциям. Всё прочее:

  ```text
  [ERROR] unknown isolation "bogus"; choose from read-committed, read-consistency, snapshot
  ```

  код выхода 2. Уровни, которые блокировали бы пишущих (`SNAPSHOT TABLE STABILITY`) или падали бы при любом параллельном изменении, сознательно не предлагаются — см. [главу о дизайне](design/#дамп-ничего-не-блокирует).
- **`--fallback-charset CHARSET`** — вторая кодировка для унаследованных баз со смешанной кодировкой: коллекция, которая не декодируется как `--charset`, перечитывается через второе подключение с этой кодировкой (`[WARNING]` называет каждую перечитанную коллекцию). Должна отличаться от `--charset`:

  ```text
  [ERROR] --fallback-charset must differ from --charset
  ```

  код выхода 2.

Параметра **пароля нет**. Пароль берётся из `ISC_PASSWORD`; если она не задана, а ввод — интерактивный терминал, fb-dump спросит пароль с выключенным эхом. В командной строке он протекал бы через `ps`, а перенаправленный ввод ведёт себя ровно как раньше — об ошибке скажет собственный отказ движка в аутентификации.

### Вывод

- **`-o`, `--out DIR`** — записать дерево сюда вместо печати скрипта в stdout. С именами объектов `--out` превращает выполнение в обновление этого дерева. Цель проверяется до любого подключения: обречённый `--out` обнаруживается за миллисекунды, а не после прихода схемы.
- **`--layout PRESET|FILE`** — раскладка каталогов: `numbered` (по умолчанию — `01_ROLES` … `13_TRIGGERS`), `plain` (`ROLES` … `TRIGGERS`), `flat` (всё в одном каталоге, файлы называются `NAME.TYPE.sql`) или путь к TOML-файлу той же формы, какую пишет `--print-layout`. Точечный экспорт в существующее дерево использует собственный манифест этого дерева, и явный `--layout` обязан с ним совпадать:

  ```text
  [ERROR] --layout differs from the layout recorded in schema/.fb-dump.toml; drop --layout to reuse it, or run a full dump to rebuild the tree
  ```

  код выхода 2. Неизвестный пресет отклоняется так же:

  ```text
  [ERROR] layout "fancy" is neither a preset (numbered, plain, flat) nor an existing file
  ```

- **`--print-layout`** — напечатать действующую раскладку в TOML и завершиться с кодом 0. База не резолвится: `fb-dump --print-layout` работает сам по себе, а `fb-dump --layout my.toml --print-layout` показывает, во что разворачивается файл.
- **`--allow-partial`** — только полный дамп: выдать результат, даже если некоторые объекты не удалось дампить (каждый назван `[WARNING]` во время работы). Без него один пропущенный объект отбрасывает весь дамп, код выхода 3, ничего не записано. При неправильном применении:

  ```text
  [ERROR] --allow-partial applies to the full dump only
  ```

  код выхода 2.
- **`--force`** — полный дамп: заменить непустой каталог без `.fb-dump.toml` или с посторонними записями; точечный экспорт: писать в такой каталог. Без `--out` смысла не имеет:

  ```text
  [ERROR] --force applies to --out only
  ```

  код выхода 2.

### Выбор объектов

- **`NAME …`** — объекты для экспорта; без них — полный дамп. Сопоставляются без учёта регистра; см. [как разбирается командная строка](#как-разбирается-командная-строка). Имя может стоять после параметра — `--quiet NAME` — это одно имя после переключателя, и падает оно лишь позже, с обычным отказом «база не задана». Отклоняется имя *за отрезком* имён: `fb-dump FIRST --quiet NAME` отвечает

  ```text
  [ERROR] unrecognized arguments: "NAME"
  ```

  код выхода 2.
- **`--type TYPE`** — тип объектов `NAME` (имя, существующее только в другой категории, тогда отсутствует как неизвестное), фильтр `--list` или — без имён — категория, к которой сужается полный дамп. Семнадцать допустимых значений: тринадцать категорий под своими ключами (`role`, `collation`, `external_function`, `generator`, `exception`, `domain`, `table`, `index`, `function`, `view`, `procedure`, `package`, `trigger`) плюс алиасы 1.x — `external-function` и `udf` отвечают внешним функциям, `sequence` — генератору, `proc` — процедуре. Отказ перечисляет их все, отсортированные ординально: `collation`, `domain`, `exception`, `external-function`, `external_function`, `function`, `generator`, `index`, `package`, `proc`, `procedure`, `role`, `sequence`, `table`, `trigger`, `udf`, `view`. Сопоставление точное и ординальное: алиас со сменой регистра — не алиас. Всё прочее:

  ```text
  [ERROR] unknown type "bogus"; choose from collation, domain, exception, external-function, external_function, function, generator, index, package, proc, procedure, role, sequence, table, trigger, udf, view
  ```

  код выхода 2.
- **`--config PATH`** — конфиг-файл проекта, `fb-dump.toml`: настройки подключения — `database`, `user`, `role`, `charset`, `isolation`, `fallback-charset`, `layout`. Без флага файл ищется подъёмом от текущего каталога; с флагом указанный файл обязан существовать. Командная строка сильнее окружения, окружение сильнее файла. Ключа для пароля в файле нет — файл, предназначенный для git, не может его нести, — а неизвестный ключ, нестроковое значение или ключ `password` — отказ, никакой догадки. Относительный `layout` разрешается от каталога самого конфиг-файла:

  ```toml
  # fb-dump.toml — коммитится рядом с деревом схемы
  database  = "localhost/3050:employee"
  user      = "SYSDBA"
  isloation = "snapshot"
  ```

  ```text
  [ERROR] fb-dump.toml: unknown keys: "isloation"
  ```
- **`--include PATTERN` / `--exclude PATTERN`** — сужают полный дамп до выборки объектов, повторяемы с обеих сторон. Паттерн — shell-glob по всему имени объекта: `*` — любая последовательность символов, `?` — один, `[a-z]` и `[!a-z]` — один внутри или вне набора, `[*]` — буквальная звёздочка; регистр сворачивается, как у NAME (`pay*` находит `PAYROLL`), а паттерн с префиксом `table/PAY*` бьёт только по таблицам. Exclude всегда сильнее include; `--include` без `--exclude` — белый список, `--exclude` без include — чёрный список по всему, а вместе exclude вырезает из include. Паттерн, не совпавший ни с чем, получает `[WARNING] … matched no object`; выборка, не оставившая ничего на базе с объектами, — `[ERROR] nothing to write …` и код 3. Фильтры идут с `--type` и с `--list` — список является пробным прогоном дампа той же команды — но не с именами объектов:

  ```text
  [ERROR] --include/--exclude cannot be combined with object names
  ```

- **`--list`** — напечатать `type<TAB>name` для каждого объекта, который оставила выборка, и завершиться с кодом 0. Не принимает ни имён, ни `--out`:

  ```text
  [ERROR] --list cannot be combined with object names
  [ERROR] --list prints to stdout; --out makes no sense with it
  ```

## Отказы, которые вы можете встретить

Отказ — это одна строка `[ERROR] сообщение` в stderr (одна на выполнение — сообщается о первом нарушенном правиле), код выхода 2, если не оговорено иное. Отказы из-за синтаксиса командной строки:

| Вы написали | fb-dump отвечает |
| :--- | :--- |
| `--quiet --verbose` | `[ERROR] --verbose cannot be used with --quiet` |
| `--verbose --quiet` | `[ERROR] --quiet cannot be used with --verbose` (имена следуют в порядке задания) |
| `--l` | `[ERROR] ambiguous option "--l" could match --layout, --list` |
| `--database` (без значения) | `[ERROR] --database expects a value` |
| `--list=1` | `[ERROR] --list takes no value` |
| `--quiet NAME` (база не задана — имя на этом месте допустимо) | `[ERROR] no database given: use --database or set FB_DATABASE` |
| `FIRST --quiet NAME` (имя за отрезком имён) | `[ERROR] unrecognized arguments: "NAME"` |
| `--type bogus` | `[ERROR] unknown type "bogus"; choose from …` |
| `--isolation bogus` | `[ERROR] unknown isolation "bogus"; choose from read-committed, read-consistency, snapshot` |
| `--config missing.toml` (именованный конфиг-файл должен существовать) | `[ERROR] the config file missing.toml does not exist` |

Правила комбинирования (проверяются до всякого действия, включая `--print-layout`):

| Вы написали | fb-dump отвечает |
| :--- | :--- |
| `--list NAME` | `[ERROR] --list cannot be combined with object names` |
| `--list -o DIR` | `[ERROR] --list prints to stdout; --out makes no sense with it` |
| `--type table` (нет имён, нет `--list`) | дамп сужается до таблиц — этот отказ исчез |
| `--include A NAME` (фильтры вместе с именами) | `[ERROR] --include/--exclude cannot be combined with object names` |
| `--allow-partial` с именами или `--list` | `[ERROR] --allow-partial applies to the full dump only` |
| `--force` без `--out` | `[ERROR] --force applies to --out only` |

Настройки подключения и раскладки (код выхода 2) и два инфраструктурных отказа (код выхода 1):

| Вы написали | fb-dump отвечает |
| :--- | :--- |
| нет `-d` и нет `FB_DATABASE` | `[ERROR] no database given: use --database or set FB_DATABASE` |
| `--fallback-charset` равен `--charset` | `[ERROR] --fallback-charset must differ from --charset` |
| `--charset bogus` | `[ERROR] unknown character set "BOGUS"; choose from NONE, OCTETS, …` |
| `--layout bogus` | `[ERROR] layout "bogus" is neither a preset (numbered, plain, flat) nor an existing file` |
| `--layout my.toml`, внутри которого `version = 2` | `[ERROR] my.toml: layout version must be the integer 1, not 2` |
| `--layout X` при обновлении дерева с раскладкой Y | `[ERROR] --layout differs from the layout recorded in DIR/.fb-dump.toml; drop --layout to reuse it, or run a full dump to rebuild the tree` |
| полный дамп в посторонний каталог (код 1) | `[ERROR] DIR is not empty and was not written by fb-dump (no .fb-dump.toml); refusing to touch it — pass --force to override` |
| полный дамп поверх дерева с манифестом и посторонним файлом `notes.txt` (код 1) | `[ERROR] DIR contains entries a full dump would delete: notes.txt — move them out (keep the tree in its own directory) or pass --force` |

Отказ о кодировке называет значение так, как его понесёт подключение, — `bogus` нормализуется до `"BOGUS"` — и перечисляет все известные ему кодировки; `…` выше скрывает этот список. Файл раскладки несёт собственную грамматику — неизвестные ключи, плохие шаблоны, каталоги, выходящие за пределы дерева, — и каждый его отказ называет файл и ключ, на котором он споткнулся; `fb-dump --print-layout` печатает корректную отправную точку, а [раздел о манифесте главы о выводе](output/#манифест) показывает форму.

У точечного выполнения есть две собственные строки: `[WARNING] Object not found: NAME` на каждое отсутствующее имя и `[ERROR] Nothing to write` (код выхода 3), когда не совпало ни одно имя.

## Коды выхода

| Код | Значение | Что вы получаете |
| :--- | :--- | :--- |
| `0` | успех | полный результат — скрипт в stdout или дерево в `--out` |
| `1` | инфраструктурный сбой | ничего не записано: сервер недоступен, цель `--out` отклонена, метаданные не декодируются |
| `2` | ошибка использования | ничего не сделано: командная строка, раскладка или настройки подключения не могут быть использованы в текущем виде |
| `3` | неполный результат | без `--allow-partial` один пропущенный объект отбрасывает полный дамп — ничего не записано; с ним неполный результат записывается, а код выхода остаётся 3. Точечный экспорт записывает найденные объекты и завершается кодом 3, когда имя не совпало ни с чем или объект был пропущен |

stdout несёт только данные; каждая диагностика — строка `[TAG] message` в stderr — `[INFO]`, `[WARNING]`, `[ERROR]`, плюс `[DEBUG]` при `-v`. Скрипт, автоматизирующий fb-dump, читает код выхода, а не stderr.

## Переменные окружения

| Переменная | Питает | По умолчанию |
| :--- | :--- | :--- |
| `FB_DATABASE` | `-d` / `--database` | — (обязательна, здесь или во флаге) |
| `ISC_USER` | `-u` / `--user` | — (нет: без пользователя шаг подключения падает — см. `-u`) |
| `ISC_PASSWORD` | пароль | спрашивается с выключенным эхом, когда не задана, а ввод — интерактивный терминал |
| `FB_ROLE` | `-r` / `--role` | — |
| `FB_CHARSET` | `--charset` | `UTF8` |
| `FB_ISOLATION` | `--isolation` | `read-committed` |

`ISC_USER` и `ISC_PASSWORD` — стандартные клиентские переменные Firebird: fb-dump читает их и передаёт провайдеру. Флаг побеждает свою переменную окружения; пустое значение считается незаданным с обеих сторон.

## Что дальше

[Применение скрипта](applying-the-script/) — что делать с тем, что пишет fb-dump, и где заканчиваются его обещания ([Известные ограничения](limits/)). В [главе о дизайне](design/) — «почему» за отказами с этой страницы.
