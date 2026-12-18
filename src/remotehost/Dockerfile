# Context contains only the externally compiled static Linux executable.
ARG RUNTIME_BASE
FROM ${RUNTIME_BASE} AS certificates
RUN microdnf -y install ca-certificates && microdnf clean all

FROM scratch
ARG SERVICE_VERSION
LABEL org.opencontainers.image.source="https://github.com/devkrity/kautuka" \
      org.opencontainers.image.version="${SERVICE_VERSION}" \
      io.kautuka.service.role="remotehost" \
      io.kautuka.service.appliance-fence="1"
COPY --from=certificates /etc/pki/ca-trust/extracted/pem/tls-ca-bundle.pem /etc/ssl/certs/ca-certificates.crt
COPY --chown=0:0 --chmod=0555 kautuka-remotehost /opt/kautuka/service
USER 65532:65532
ENTRYPOINT ["/opt/kautuka/service"]
