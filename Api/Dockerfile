# STAGE 1: Build (.NET 11 SDK)
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

# Copy csproj first to cache NuGet package restores
COPY ["CaratFlow.Api/CaratFlow.Api.csproj", "CaratFlow.Api/"]
RUN dotnet restore "CaratFlow.Api/CaratFlow.Api.csproj"

# Copy remaining source and publish
COPY . .
WORKDIR /src/CaratFlow.Api
RUN dotnet publish "CaratFlow.Api.csproj" -c Release -o /app/publish /p:UseAppHost=false

# STAGE 2: Runtime (.NET 11 ASP.NET Runtime)
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
WORKDIR /app

# Official .NET images default to port 8080; set to 80 to match docker-compose.yml
ENV ASPNETCORE_HTTP_PORTS=80
EXPOSE 80

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "CaratFlow.Api.dll"]