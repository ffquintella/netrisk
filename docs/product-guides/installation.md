# ⚙️ Installation

## Step 1 - Create a database

NetRisk is projected to work with MariaDB and the first step is to create a database and a user to connect. We do not include here instructions on how to install or configure MariaDB, but it should be pretty easy to find online.&#x20;



You will need a database ( you can choose any name here, we selected netriskdb).&#x20;

To do so, connect to maria db a use:

```sql
CREATE DATABASE netriskdb
  CHARACTER SET = 'utf8mb4'
  COLLATE = 'utf8mb4_unicode_ci';
```

Now you need to create a user with?

{% hint style="info" %}
Always choose a meaningful username and secure, random password!&#x20;

(The values here are only examples. NEVER USER THEM)
{% endhint %}

```sql
CREATE USER netriskdbuser@localhost IDENTIFIED BY 'supersecretpassword';
```

## Step 2 - Install Application - Using Puppet

Our preferred way to install NetRisk is using puppet and the dockerapp\_netrisk module that can be found on puppet forge [here](https://forge.puppet.com/modules/ffquintella/dockerapp\_netrisk/readme).&#x20;

The module will install the application using docker and download the images.&#x20;

The best way to configure it is using hiera with these parameters:

```yaml
---
classes:
  - dockerapp_netrisk

dockerapp_netrisk::service_name: netrisk
dockerapp_netrisk::version: '0.52.1'
dockerapp_netrisk::api_server: localhost
dockerapp_netrisk::api_protocol: https
dockerapp_netrisk::api_port: 5443
dockerapp_netrisk::website_port: 6443
dockerapp_netrisk::website_protocol: https
dockerapp_netrisk::website_server: localhost
dockerapp_netrisk::db_server: localhost
dockerapp_netrisk::db_port: 3306
dockerapp_netrisk::db_schema: netriskdb
dockerapp_netrisk::db_user: netriskdbuser
dockerapp_netrisk::db_password: supersecretpassword
dockerapp_netrisk::api_ssl_cert_file: /etc/pki/certs/netrisk.pfx
dockerapp_netrisk::api_ssl_cert_pwd: xxx
dockerapp_netrisk::website_ssl_cert_file: /etc/pki/certs/netrisk.pfx
dockerapp_netrisk::website_ssl_cert_pwd: xxx
dockerapp_netrisk::logging: Information
dockerapp_netrisk::email_from: netrisk@localhost
dockerapp_netrisk::email_server: smtp.netrisk.app
dockerapp_netrisk::email_port: 25
dockerapp_netrisk::enable_api: true
dockerapp_netrisk::enable_website: true
dockerapp_netrisk::enable_console: true 
```

### Plugins reaching the background-job host

{% hint style="warning" %}
The Hiera keys below are delivered by `dockerapp_netrisk` module 1.7.0 (task **T407**, design S57, [Plugin distribution](../features/plugin-distribution.md)). They are covered by that module's rspec-puppet cases (run under Regent, not real Puppet); none of this has been run by Puppet on a real host with the containers (T404 is abandoned, so that observation is not scheduled).
{% endhint %}

The design installs a plugin once, on the API, and has the background-job host fetch every plugin the API loaded. These are the keys:

```yaml
# Delivered by T407 (host module 1.7.0)
dockerapp_netrisk::plugin_sync_api_cert_sha256:       # one value, or two while renewing (current, next)
  - 'AB12…(64 hex characters)'
dockerapp_netrisk::secret_master_key: '…'             # optional; see below
dockerapp_netrisk::plugins:                           # plugins Puppet installs into the API's plugins mount
  BastionVaultPlugin:
    source: 'https://…/BastionVaultPlugin-1.8.0.zip'
    version: '1.8.0'
    sha256: '…'
```

* **`plugin_sync_api_cert_sha256`** is the SHA-256 of the API's DER leaf certificate, from `openssl x509 -noout -fingerprint -sha256`. It would be rendered as `PluginSync:ApiCertificateSha256` in the job host's `appsettings.json`, next to `PluginSync:ApiUrl` (built from `api_server` and `api_port`, `https://` only). Renewing the API's certificate: add the new pin next to the current one, deploy the new certificate, remove the old pin within 7 days.
* **`secret_master_key` and the key file.** The API, the job host and the console must hold the **same** credential master key, as one file at `/var/netrisk/NRServer/secrets/master.key`, mounted read-only into the three containers, with `Secrets:MasterKeyManagedExternally=true`. A value in Hiera is written to that file (it needs its `=` padding; the first write is refused when it differs from the key the API already uses); with none, the module creates the file once and adopts the API's existing key on an existing installation (a freshly generated key would orphan every stored credential), and refuses to generate one when that key is malformed or hardware-sealed. Before module 1.7.0 the Hiera value did **not** reach the application: each container generated and kept its own key, so on upgrade check that the console and job host encrypted nothing under theirs (the mount hides it). `master_key_backup_dir` optionally keeps a root-owned copy for your secrets backup. The file is the one thing to back up, encrypted and apart from the database backups; losing it makes every stored credential unrecoverable. See [SECRETS.md](../security/SECRETS.md) §3.7.
* **`plugins`** downloads each package (`https://` only) with checksum verification into a versioned directory of the API's plugins mount, never purging it, and restarts the API. The job host receives no plugin files from Puppet: the module mounts an empty host directory at its `/netrisk/Plugins`, so synced plugins survive a restart.
* **`plugin_sync_url`** (optional) overrides the default `https://<api_server>:<api_port>`. While the API and job host run on the same host, no pin is passed, sync stays off and Puppet warns until `plugin_sync_api_cert_sha256` is set.

The container variables the host module passes (T407). The container-layer Puppet renders them today (T400, T405); none is a secret, and the plugin-sync token is never one of them (the API provisions it in the database):

| Container variable | Containers | Rendered as | Unset |
|---|---|---|---|
| `FACTER_PLUGIN_SYNC_URL` | backgroundjobs | `PluginSync:ApiUrl` (`https://` only) | sync off; the local `Plugins/` folder serves |
| `FACTER_PLUGIN_SYNC_API_CERT_SHA256` | backgroundjobs | `PluginSync:ApiCertificateSha256` (one or two pins) | trust-store validation |
| `FACTER_SECRET_MASTER_KEY_MANAGED` | api, backgroundjobs, console | `Secrets:MasterKeyManagedExternally: true` when `true` | today's key chain |

A value that would break `appsettings.json` (a quote, a backslash, a control character, or a space in the URL) is not rendered: Puppet logs a warning and sync stays off.

**What an operator does by hand where the module is older than 1.7.0 or sync is not configured.** Install the plugin on the API (*Admin → Plugins → upload*, or copy it into the API's plugins mount) **and also copy it into the background-job host's plugins folder**: the job host's local `Plugins/` folder is the supported fallback and serves exactly as before while `PluginSync:ApiUrl` is empty. Do not set the sync settings by editing a container's rendered `appsettings.json`: the container's entrypoint runs Puppet when it starts, so a hand edit can be overwritten at the next start (not verified); set the container variables above instead. Sync also needs the shared master key file, which module 1.7.0 and later mount.



## Step 3 - Initialize DB

Using the console client, initialize the database with the following command:

```
netrisk-console database init
```



## Step 4 - Create the first user

Now you need to create your first application user. To do so, use the following command on the console client:

```
 netrisk-console user add
```

{% hint style="info" %}
You can list your current users with the command: ConsoleClient user list
{% endhint %}



## Upgrade notes

`netrisk-console database update` applies every database version between the one recorded in `settings.db_version`
and the one the console ships. A version that stops leaves `db_version` at the previous one; fix what it names and run
the command again.

### db_version 128 — one mitigation per risk (T500)

Version 128 makes `mitigations.risk_id` unique. An installation where some risk already has more than one mitigation
stops with `Cannot add uq_mitigations_risk_id: N risk(s) have more than one mitigation. Nothing was changed.` The upgrade
never picks or deletes a plan for you: each one can carry tasks, teams, controls, files and economics. To list them:

```sql
SELECT m.risk_id, m.id AS mitigation_id, m.last_update, m.mitigation_percent,
       (r.mitigation_id = m.id) AS shown_on_risk,
       (SELECT COUNT(*) FROM mitigation_tasks t WHERE t.mitigation_id = m.id) AS tasks,
       (SELECT COUNT(*) FROM mitigation_to_team x WHERE x.mitigation_id = m.id) AS teams,
       (SELECT COUNT(*) FROM mitigation_to_controls c WHERE c.mitigation_id = m.id) AS controls,
       (SELECT COUNT(*) FROM nr_files f WHERE f.mitigation_id = m.id) AS files
FROM mitigations m JOIN risks r ON r.id = m.risk_id
WHERE m.risk_id IN (SELECT risk_id FROM mitigations GROUP BY risk_id HAVING COUNT(*) > 1)
ORDER BY m.risk_id, m.last_update DESC, m.id DESC;
```

Before 128 the residual job used the newest row (first in that list) while the risk screen could show another, so
check with the risk owner which plan is real. Take a backup (`netrisk-console database backup`), then for each risk:
move what you keep from the other rows to the kept one (`UPDATE mitigation_tasks SET mitigation_id = <kept> WHERE
mitigation_id = <other>`, and the same for `mitigation_to_team`, `mitigation_to_controls` and `nr_files`), point the
risk at it (`UPDATE risks SET mitigation_id = <kept> WHERE id = <risk>`) and delete the others
(`DELETE FROM mitigations WHERE id = <other>`; that also deletes their remaining tasks, economics and dependencies).
Then run `netrisk-console database update` again.

## Running console commands on a deployed host

Every `netrisk-console` command in this documentation runs inside the console container. That
container is a keepalive — its entrypoint ends in `tail -f /dev/null` — so commands reach it through
`docker exec`, and the image puts the launcher on `PATH` for exactly that:

```
sudo docker exec -ti netrisk-<env>_console netrisk-console database status
```

Use `netrisk-console` and not `/netrisk/ConsoleClient`. The two are not interchangeable:

* **`docker exec` does not inherit the entrypoint's environment.** It builds a fresh one from the
  image configuration. The database credential is not in the image — security finding NR-2026-025
  moved it out of `appsettings.json` into `/netrisk/netrisk.env`, mode 0600, which the entrypoint
  loads into PID 1 and nowhere else. The launcher re-reads that file per invocation.
* **The working directory matters.** `appsettings.json` is resolved against it and registered as
  non-optional, so the binary has to run from `/netrisk`. The launcher does the `cd`.

Console images from 2.17.4 on also read `/netrisk/netrisk.env` in the binary itself, so a direct
`/netrisk/ConsoleClient` invocation resolves the credential too — but it still needs the right
working directory, and older images do not have that fallback. `NETRISK_ENV_FILE` overrides the path
when running the binary outside a container.

{% hint style="warning" %}
If your host has its own `/usr/local/bin/netrisk-console` wrapper, check what it runs. A wrapper
predating 2.17.0 typically contains
`docker exec -ti <container> /bin/bash -c "cd /netrisk; /netrisk/ConsoleClient $1 $2 $3 $4"`, which
bypasses the in-image launcher and truncates your command at four arguments. The correct body is:

```bash
#!/usr/bin/env bash
exec docker exec -ti "netrisk-<env>_console" netrisk-console "$@"
```

Do not have the wrapper `source` `/netrisk/netrisk.env` to fix this. The connection string contains
`;`, which the shell reads as a command separator; that is the 2.17.0 regression the entrypoints
document at length.
{% endhint %}
