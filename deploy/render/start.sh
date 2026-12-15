#!/usr/bin/env bash
# Starts the CRM (8081) and Messaging (8082) services inside the container, then the gateway on Render's $PORT.
# Only the gateway is reachable from outside; the services talk to each other on localhost.
set -uo pipefail

# The services find each other here, whatever the Render environment says
export Messaging__BaseUrl="http://localhost:8082"
export Crm__BaseUrl="http://localhost:8081"
export ReverseProxy__Clusters__crm__Destinations__d1__Address="http://localhost:8081/"
export ReverseProxy__Clusters__messaging__Destinations__d1__Address="http://localhost:8082/"
# Render's free plan blocks SMTP: email goes through Brevo's HTTPS API, and email to anyone who is not a
# test recipient becomes a dry run instead of a failed SMTP connection
export Smtp__Host=""

cd /app/crm && ASPNETCORE_HTTP_PORTS=8081 dotnet GrowthDesk.Crm.Api.dll &
cd /app/messaging && ASPNETCORE_HTTP_PORTS=8082 dotnet GrowthDesk.Messaging.Api.dll &
cd /app/gateway && ASPNETCORE_HTTP_PORTS="${PORT:-10000}" dotnet GrowthDesk.Gateway.dll &

# If any of the three stops, stop the container so Render restarts it rather than serving half an app
wait -n || true
echo "A GrowthDesk process exited; stopping the container so Render restarts it" >&2
kill 0 2>/dev/null
exit 1
