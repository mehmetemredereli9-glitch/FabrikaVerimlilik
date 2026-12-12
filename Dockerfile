# syntax=docker/dockerfile:1
# FabrikaVerimlilik MES — çok aşamalı imaj: SDK ile derlenir, yalnızca çalışma zamanıyla (ASP.NET) taşınır.

# ---- 1) Derleme ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Önce yalnızca proje dosyası: paketler değişmedikçe "restore" katmanı önbellekten gelir.
COPY FabrikaVerimlilik.csproj ./
RUN dotnet restore FabrikaVerimlilik.csproj

COPY . .
RUN dotnet publish FabrikaVerimlilik.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

# ---- 2) Çalışma ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# PostgreSQL yedeği için pg_dump / pg_restore. Sürüm sunucudan (postgres:17) eski olamaz; bu yüzden PGDG deposu.
RUN apt-get update \
    && apt-get install -y --no-install-recommends postgresql-common ca-certificates \
    && /usr/share/postgresql-common/pgdg/apt.postgresql.org.sh -y \
    && apt-get install -y --no-install-recommends postgresql-client-17 \
    && rm -rf /var/lib/apt/lists/*

# Veritabanı, yedekler ve oturum anahtarları kalıcı volume'da (/app/data) tutulur.
RUN mkdir -p /app/data/backups /app/data/keys && chown -R $APP_UID /app/data
COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:8080 \
    ConnectionStrings__DefaultConnection="Data Source=/app/data/FabrikaVerimlilik.db" \
    Storage__BackupDirectory=/app/data/backups \
    Storage__DataProtectionKeys=/app/data/keys

# Root olmayan kullanıcı (resmi .NET imajlarının "app" kullanıcısı).
USER $APP_UID
EXPOSE 8080
VOLUME ["/app/data"]

ENTRYPOINT ["dotnet", "FabrikaVerimlilik.dll"]
