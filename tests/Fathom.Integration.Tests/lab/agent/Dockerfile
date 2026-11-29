# A real net-snmp agent for the lab: Debian's snmpd, configured at start from its environment (entrypoint.sh);
# snmp (the tools) only for the health check compose.yaml runs.
FROM docker.io/library/debian:bookworm-slim
RUN apt-get update \
 && apt-get install -y --no-install-recommends snmpd snmp \
 && rm -rf /var/lib/apt/lists/*
COPY entrypoint.sh /entrypoint.sh
RUN chmod +x /entrypoint.sh
EXPOSE 161/udp
ENTRYPOINT ["/entrypoint.sh"]
