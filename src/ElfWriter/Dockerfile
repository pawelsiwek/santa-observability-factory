# elf-writer — build context is the repository root:  docker build -f src/ElfWriter/Dockerfile -t elf-writer .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/Factory.Shared/Factory.Shared.csproj src/Factory.Shared/
COPY src/ElfWriter/ElfWriter.csproj src/ElfWriter/
RUN dotnet restore src/ElfWriter/ElfWriter.csproj
COPY src/Factory.Shared/ src/Factory.Shared/
COPY src/ElfWriter/ src/ElfWriter/
COPY prompts/ prompts/
COPY data/ data/
RUN dotnet publish src/ElfWriter/ElfWriter.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# Sample gifts for the local Azurite pool (LOCAL_POOL_DIR); ignored on Azure.
COPY tools/local-pool/ /app/local-pool/
# The aspnet base image listens on 8080 (ASPNETCORE_HTTP_PORTS).
ENV DOTNET_gcServer=0
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "ElfWriter.dll"]
