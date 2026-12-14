# The service image: docker build -t kodex .
# compose.yaml runs `migrate` in it first, then starts it (INSTALL.md).

# The web app; the lockfile first, so the install is cached until a package changes.
FROM node:22-alpine AS web
WORKDIR /web
COPY Kodex.Web/package.json Kodex.Web/package-lock.json ./
RUN npm ci
COPY Kodex.Web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# The solution-wide build files first, so a restore is cached until a package changes.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY Kodex/Kodex.csproj Kodex/
RUN dotnet restore Kodex/Kodex.csproj
COPY Kodex/ Kodex/
RUN dotnet publish Kodex/Kodex.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
# LibreOffice reads old .doc files (converted to .docx on the fly); DejaVu gives it Cyrillic glyphs.
# pdftoppm (poppler-utils) and Tesseract with Russian and Kazakh recognize scans after each scan of the library.
RUN apt-get update \
    && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends libreoffice-writer-nogui fonts-dejavu \
       poppler-utils tesseract-ocr tesseract-ocr-rus tesseract-ocr-kaz \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
# The service answers the app's files and index.html for its routes (Program.cs).
COPY --from=web /web/dist/kodex-web/browser wwwroot/
# soffice writes a profile under HOME; the non-root user must own it.
ENV HOME=/tmp
# Without an appsettings file every request and SQL command is logged; keep the framework to warnings, Kodex's own lines stay.
ENV Logging__LogLevel__Microsoft=Warning \
    Logging__LogLevel__System.Net.Http.HttpClient=Warning \
    Logging__LogLevel__Microsoft.Hosting.Lifetime=Information
USER $APP_UID
# The connection string, the library folder and the optional VITRUVIUS sign-in come from the environment; port 8080 is the image default.
ENTRYPOINT ["dotnet", "Kodex.dll"]
