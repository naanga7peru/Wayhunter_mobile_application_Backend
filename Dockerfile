# Stage 1 - Build Angular Admin Dashboard
FROM node:24.22.1-bookworm AS angular-build

WORKDIR /frontend

RUN git clone --no-checkout https://github.com/naanga7peru/Wayhunter_mobile_application_admindashboard_angular.git . \
    && git checkout --detach 412162f0f941e56166ddeae535ffa4326f4d2e1e

RUN npm ci --include=dev

RUN npm run build -- --configuration production


# Stage 2 - Build ASP.NET Core Backend
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build

WORKDIR /src

COPY . .

RUN dotnet restore src/Wayhunter.Api/Wayhunter.Api.csproj

RUN dotnet publish src/Wayhunter.Api/Wayhunter.Api.csproj \
    -c Release -o /app/publish --no-restore


# Stage 3 - Combined Production Runtime
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime

WORKDIR /app

COPY --from=build /app/publish .

COPY --from=angular-build /frontend/dist/wayhunter-admin/browser/ ./wwwroot/

ENV ASPNETCORE_ENVIRONMENT=Production
ENV ASPNETCORE_URLS=http://0.0.0.0:10000

EXPOSE 10000

ENTRYPOINT ["dotnet", "Wayhunter.Api.dll"]