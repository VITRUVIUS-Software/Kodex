# Kodex

Сервис нормативных документов с открытым кодом: индексирует папку с нормами, ищет по обозначению и тексту, даёт читать, помечать и собирать норм-паки. Kaska Studio и другие клиенты ищут и читают нормы через его API.

Организация разворачивает свой экземпляр со своими документами: они не покидают её сервер.

Статус: сервис, его API и веб-интерфейс (читалка и администрирование) готовы. Дизайн — [docs/specs/2026-12-04-kodex-design.md](docs/specs/2026-12-04-kodex-design.md).

## Установка

Один образ и `compose.yaml`: [INSTALL.ru.md](INSTALL.ru.md) (English: [INSTALL.md](INSTALL.md)).

Собрать образ из исходников и запустить (для разработки; `.env` — как в инструкции):

```sh
docker compose -f compose.yaml -f compose.dev.yaml up -d --build
```

## Разработка веб-интерфейса

Интерфейс — Angular-приложение в `Kodex.Web/`; в образ его собирает Node-этап Dockerfile, сервис отдаёт его с того же адреса, что и API. Для работы над ним поднимите сервис (порт 8080, см. выше) и запустите:

```sh
cd Kodex.Web
npm ci          # один раз
npm start       # http://localhost:4200, запросы /api и /health идут на сервис на 8080 через proxy.conf.json
npm test        # тесты (Vitest)
npm run build   # сборка в dist/kodex-web/browser
```

`compose.dev.yaml` — надстройка над `compose.yaml`, а не самостоятельный файл: всегда `-f compose.yaml -f compose.dev.yaml`.

## API

Все запросы, ответы и коды ошибок: [docs/API.md](docs/API.md).

Лицензия: [AGPL-3.0](LICENSE).
