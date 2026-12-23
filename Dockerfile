# One Dockerfile, three runtime targets: api, mcp, simulator.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /src
COPY global.json TubeMes.slnx ./
COPY src/ src/
RUN dotnet publish src/TubeMes.Api -c Release -o /out/api \
 && dotnet publish src/TubeMes.Mcp -c Release -o /out/mcp \
 && dotnet publish src/TubeMes.Simulator -c Release -o /out/simulator \
 && dotnet publish src/TubeMes.Agent -c Release -o /out/agent

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS api
WORKDIR /app
COPY --from=build /out/api .
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "TubeMes.Api.dll"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS mcp
WORKDIR /app
COPY --from=build /out/mcp .
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "TubeMes.Mcp.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS simulator
WORKDIR /app
COPY --from=build /out/simulator .
USER app
ENTRYPOINT ["dotnet", "TubeMes.Simulator.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS agent
WORKDIR /app
COPY --from=build /out/agent .
USER app
ENTRYPOINT ["dotnet", "TubeMes.Agent.dll"]
