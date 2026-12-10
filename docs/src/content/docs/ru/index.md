---
title: Обзор
description: Читает живой каталог Firebird 3/4/5 и выгружает схему в SQL — один упорядоченный скрипт применения в stdout либо один файл .sql на объект в дереве каталогов.
hero:
  title: firebird-dump-schema
  tagline: 'fb-dump читает живой каталог Firebird 3/4/5 и выгружает схему в SQL: один упорядоченный скрипт применения в stdout либо один файл .sql на объект в дереве каталогов (--out). Один нативный исполняемый файл на ОС — без установки рантайма и без клиентской библиотеки Firebird.'
  actions:
    - text: Начало за шестьдесят секунд
      link: '#шестьдесят-секунд'
      icon: right-arrow
    - text: Открыть на GitHub
      link: https://github.com/deliciousNesquik/firebird-dump-schema
      icon: external
      variant: minimal
---

## Шестьдесят секунд

1. **Установите** — скачайте zip под вашу платформу из [Releases](https://github.com/deliciousNesquik/firebird-dump-schema/releases), распакуйте, сверьте SHA256 (в [разделе установки README](https://github.com/deliciousNesquik/firebird-dump-schema#install) есть таблица и контрольные суммы).
2. **Дампите** — укажите базу:
   ```bash
   export ISC_PASSWORD=…                    # the password has no flag, by design
   fb-dump -d employee -u SYSDBA > schema.sql   # the apply script, or:
   fb-dump -d employee -u SYSDBA -o schema/     # the tree
   ```
   (полный справочник: [справочник по командам](cli/))
3. **Примените** — выполните скрипт на *пустой* базе Firebird, и схема вернётся ([Применение скрипта](applying-the-script/)).

Два артефакта в двух предложениях: **скрипт** — это исполняемый SQL в порядке применения: роли первыми, заголовки процедур прежде всего, что их вызывает, комментарии и гранты последними, — написанный так, чтобы восстановить схему за один проход. **Дерево** — та же схема в виде читаемых и сравниваемых файлов плюс манифест `.fb-dump.toml` — то, что вы храните в git и обновляете объект за объектом командой `fb-dump -d employee -u SYSDBA LC_PARENT -o schema/`.

## Руководство

- [Справочник по командам](cli/) — каждый режим и каждый флаг: значения по умолчанию, точные тексты отказов, коды выхода, переменные окружения.
- [Что fb-dump записывает](output/) — скрипт, дерево, манифест, списки; реальный вывод по всему тексту.
- [Почему всё устроено именно так](design/) — дизайн-обоснование: канонический вывод, нативный бинарник, дампы «всё или ничего», триггеры и хвост, детерминизм.
- [Применение скрипта](applying-the-script/) — два артефакта, порядок применения, семантика кода выхода 3.
- [Известные ограничения](limits/) — пять форм, где применение или повторный дамп требуют внимания.
- [Записи об архитектурных решениях](https://github.com/deliciousNesquik/firebird-dump-schema/tree/main/docs/adr) — полные дизайн-аргументы за [главой о дизайне](design/).
- [Глоссарий](https://github.com/deliciousNesquik/firebird-dump-schema/blob/main/GLOSSARY.md) — термины Firebird и fb-dump, которые использует документация.

В [README](https://github.com/deliciousNesquik/firebird-dump-schema#readme) репозитория — таблица установки, проверка SHA256, сборка из исходников и быстрый старт; этот сайт — полное руководство.

Сайт доступен на английском и русском языках.
