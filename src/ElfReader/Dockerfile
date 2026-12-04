# elf-reader — build context is the repository root:  docker build -f src/ElfReader/Dockerfile -t elf-reader .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/Factory.Shared/Factory.Shared.csproj src/Factory.Shared/
COPY src/ElfReader/ElfReader.csproj src/ElfReader/
RUN dotnet restore src/ElfReader/ElfReader.csproj
COPY src/Factory.Shared/ src/Factory.Shared/
COPY src/ElfReader/ src/ElfReader/
COPY prompts/ prompts/
COPY data/ data/
RUN dotnet publish src/ElfReader/ElfReader.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# The aspnet base image listens on 8080 (ASPNETCORE_HTTP_PORTS).
ENV DOTNET_gcServer=0
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "ElfReader.dll"]
