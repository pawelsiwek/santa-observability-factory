# workshop — build context is the repository root:  docker build -f src/Workshop/Dockerfile -t workshop .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/Factory.Shared/Factory.Shared.csproj src/Factory.Shared/
COPY src/Workshop/Workshop.csproj src/Workshop/
RUN dotnet restore src/Workshop/Workshop.csproj
COPY src/Factory.Shared/ src/Factory.Shared/
COPY src/Workshop/ src/Workshop/
COPY prompts/ prompts/
COPY data/ data/
RUN dotnet publish src/Workshop/Workshop.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# The aspnet base image listens on 8080 (ASPNETCORE_HTTP_PORTS).
ENV DOTNET_gcServer=0
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Workshop.dll"]
