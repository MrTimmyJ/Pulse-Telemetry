FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Pulse.Core/ Pulse.Core/
COPY worker/ worker/
RUN dotnet publish worker/Pulse.Worker.csproj -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out .
ENTRYPOINT ["dotnet", "Pulse.Worker.dll"]
