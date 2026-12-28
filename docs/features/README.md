# Features

This directory contains per-feature documentation for NetRisk. Each file describes one functional area: its purpose, key concepts, current capabilities, and known limitations.

These are placeholder stubs — contributions welcome.

> Para uma leitura transversal — quais destas áreas cobrem quais atividades da metodologia de
> referência MIGR-TI/IA — ver
> [docs/methodology/migr-ti-ia-coverage.md](../methodology/migr-ti-ia-coverage.md).

## Index

- [Risk Management](risk-management.md)
- [Risk governance, approval workflows and the business review portal](risk-governance.md)
  - [Mandatory flags, Gate A and Top Risks](risk-flags-gate-a.md)
  - [Treatment economics: monetary cost, Gates C and D, target level](treatment-economics.md)
  - [Tail statistics and portfolio: P95, CVaR, loss decomposition, correlation and Gate B](tail-statistics-portfolio.md)
  - [KRIs, mandatory reassessment triggers and the methodology's metrics](kri-reassessment-metrics.md)
  - [Archive with reopening conditions, incident backtesting, the risk committee and the third line](archive-backtesting-committee.md)
  - [Third-party register: HECVAT, SBOM, sub-processors, contract terms, concentration and exit plan](third-party-register.md)
  - [LGPD data catalogue: legal basis, purpose, retention, location, transfer, RIPD and legal requirements](lgpd-data-catalogue.md)
  - [AI governance: model inventory, flag 11, model metrics and the human override rate](ai-governance.md)
- [Business impact analysis and continuity: MTPD/MAO, RTO, RPO, dependencies, restoration tests](business-continuity.md)
- [Vulnerability Management](vulnerability-management.md)
  - [Exploitation signals: CISA KEV, EPSS, MITRE ATT&CK and the prioritization](exploitation-signals.md)
  - [Findings filter helper: chips, quick filters, field-aware popover, query mode and saved views](findings-filter-helper.md)
  - [Hosts affected by one vulnerability: plugin, CVE or title key and the Affected servers dialog](findings-affected-hosts.md)
- [Scanner importers and finding ingestion](scanner-importers.md)
  - [Host attribution: assessment date, entity assignment and code-scanner targets](host-entity-assignment.md)
- [Incident Management](incident-management.md)
- [Incident Response Plans](incident-response-plans.md)
- [Entity Management](entity-management.md)
  - [Entity change history: every change recorded, a person's included, and the History button](entity-history.md)
- [Computer Management](computer-management.md)
- [Assessments](assessments.md)
  - [Comment and evidence per answer in an assessment run](assessment-answer-evidence.md)
- [Authentication](authentication.md)
- [Enterprise authentication: SSO, SCIM and WebAuthn](enterprise-authentication.md)
  - [Security-key sign-in (FIDO2 / YubiKey) in place of the password](security-key-login.md)
  - [Systemic API for entities and hosts, delegated API-token permissions and the token screens](systemic-api-entities-hosts.md) — guides: [integrators](../product-guides/systemic-api.md), [operators](../product-guides/api-tokens.md)
- [Global scope without administration: the `global_scope` permission](global-scope-permission.md)
- [Closing a risk past the governance rules: the `risk_administrator` permission](risk-administrator-permission.md)
- [Notification channels](notification-channels.md)
- [Issue-tracker synchronization](issue-tracker-sync.md)
- [Jira Service Management & Assets](jira-service-management.md)
- [Posture integrations: Trend Micro Vision One and SecurityScorecard](posture-integrations.md)
- [Planned: Cyber Risk Overview dashboard and the ICR configuration screens](risk-overview-dashboard.md) — implements the [ICR methodology](../methodology/icr-indice-consolidado-de-risco.md)
  - [Planned: customisable main dashboard and risk-index highlights](customizable-dashboard.md)
- [External secret vaults (BastionVault)](secret-vaults.md)
  - [FerroGate machine token on BastionVault App ID logins](ferrogate-machine-token-appid.md)
  - [Planned: moving the BastionVault plugin onto `BastionVault.IntegrationSdk`](bastionvault-integration-sdk-migration.md)
- [Reports](reports.md)
- [Plugins](plugins.md)
  - [Planned: the job host syncs its plugins from the API](plugin-distribution.md) — decision record [ADR 0002](../adr/0002-plugins-distributed-from-the-api.md)
  - [Partly built: plugin navigation items, windows and data access, granted at install time](plugin-extensions.md) — decision record [ADR 0003](../adr/0003-plugin-extensions-declarative-and-granted.md)
