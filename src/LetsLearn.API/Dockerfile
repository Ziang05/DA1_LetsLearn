# ASP.NET runtime (production base)
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS base
WORKDIR /app

# Local OCR dependencies: student documents are never sent to a hosted OCR vendor.
RUN apt-get update && apt-get install -y --no-install-recommends \
    poppler-utils tesseract-ocr tesseract-ocr-eng tesseract-ocr-vie \
    && rm -rf /var/lib/apt/lists/*

# Expose API port
EXPOSE 8080

# Build stage
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src

# Copy tất cả csproj để restore trước (bao gồm Infrastructure)
COPY ["LetsLearn.API/LetsLearn.API.csproj", "LetsLearn.API/"]
COPY ["LetsLearn.Core/LetsLearn.Core.csproj", "LetsLearn.Core/"]
COPY ["LetsLearn.UseCases/LetsLearn.UseCases.csproj", "LetsLearn.UseCases/"]
COPY ["LetsLearn.Infrastructure/LetsLearn.Infrastructure.csproj", "LetsLearn.Infrastructure/"]

RUN dotnet restore "LetsLearn.API/LetsLearn.API.csproj"

# Copy toàn code
COPY . .

# Build
RUN dotnet build "LetsLearn.API/LetsLearn.API.csproj" -c $BUILD_CONFIGURATION -o /app/build

# Publish stage
FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "LetsLearn.API/LetsLearn.API.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

# Final image
FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .

ENTRYPOINT ["dotnet", "LetsLearn.API.dll"]
