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
# ONNX Runtime brings its library for every platform; the image needs Linux only.
RUN dotnet publish Kodex/Kodex.csproj -c Release --no-restore -o /app \
    && find /app/runtimes -mindepth 1 -maxdepth 1 ! -name 'linux-*' -exec rm -rf {} +

FROM mcr.microsoft.com/dotnet/aspnet:10.0
# LibreOffice reads old .doc files (converted to .docx on the fly); DejaVu gives it Cyrillic glyphs.
# pdftoppm (poppler-utils) and Tesseract with Russian and Kazakh recognize scans after each scan of the library.
RUN apt-get update \
    && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends libreoffice-writer-nogui fonts-dejavu \
       poppler-utils tesseract-ocr tesseract-ocr-rus tesseract-ocr-kaz \
    && rm -rf /var/lib/apt/lists/*
# multilingual-e5-small and its vocabulary for search by meaning, at fixed revisions, checked by hash
# (Library/Embeddings.cs; dev/e5-reference.py checks a new one). Nothing is fetched when the service runs.
# The model is int8 with reduced range, the form for processors without VNNI too (AMD Zen 2/3, older Intel), where full-range int8 can saturate.
ARG E5=https://huggingface.co/intfloat/multilingual-e5-small/resolve/614241f622f53c4eeff9890bdc4f31cfecc418b3/onnx
ARG E5_INT8=https://huggingface.co/Xenova/multilingual-e5-small/resolve/761b726dd34fb83930e26aab4e9ac3899aa1fa78/onnx
# Made first: a folder ADD makes would get the files' mode, and the service could not enter it.
RUN mkdir -p /app/model
ADD --chmod=644 --checksum=sha256:f80102d3f2a1229f387d3c81909990d8945513e347b0eab049f7de3c6f98c193 ${E5_INT8}/model_quantized.onnx /app/model/model.onnx
ADD --chmod=644 --checksum=sha256:cfc8146abe2a0488e9e2a0c56de7952f7c11ab059eca145a0a727afce0db2865 ${E5}/sentencepiece.bpe.model /app/model/sentencepiece.bpe.model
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
