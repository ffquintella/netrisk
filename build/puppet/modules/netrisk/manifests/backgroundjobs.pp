# == Class: srnet::params
#
# Defines default values for srnet module
#
class netrisk::backgroundjobs (
  $netrisk_url = $netrisk::params::netrisk_url,
  
  # Database Settings
  $dbserver   = $netrisk::params::dbserver,
  $dbuser     = $netrisk::params::dbuser,
  $dbport     = $netrisk::params::dbport,
  $dbpassword = $netrisk::params::dbpassword,
  $dbschema   = $netrisk::params::dbschema,

  #Server
  $server_logging          = $netrisk::params::server_logging,


  $user = $netrisk::params::user,
  $uid  = $netrisk::params::uid,

  # S57: plugin sync (T400) and the managed master key (T405). No credential: the API provisions it in the database.
  $plugin_sync_url             = $netrisk::params::plugin_sync_url,
  $plugin_sync_api_cert_sha256 = $netrisk::params::plugin_sync_api_cert_sha256,
  $secret_master_key_managed   = $netrisk::params::secret_master_key_managed,
  
  
) inherits netrisk::params  {

  # Security finding NR-2026-025. The database credential is written to an environment file with
  # mode 0600 owned by the service account rather than into appsettings.json, and the entrypoint
  # sources it before starting the process. `show_diff => false` keeps the secret out of the Puppet
  # run report, which is otherwise a second place it ends up in plaintext.
  file{'/netrisk/netrisk.env':
    ensure    => file,
    owner     => $user,
    mode      => '0600',
    show_diff => false,
    content   => epp('netrisk/env/netrisk.env.epp', {
      'db_server'   => $dbserver,
      'db_user'     => $dbuser,
      'db_port'     => $dbport,
      'db_password' => $dbpassword,
      'db_schema'   => $dbschema,
    })
  }

  # A value that could break out of its JSON string is not rendered, and sync stays off. The application checks the
  # rest (https only, pin format) and names the setting in its own error; a bad pin never falls back to the trust store.
  if $plugin_sync_url == '' {
    $plugin_sync_render = false
  } elsif $plugin_sync_url =~ /\A[^"\\[:cntrl:][:space:]]+\z/ and $plugin_sync_api_cert_sha256 =~ /\A[^"\\[:cntrl:]]*\z/ {
    $plugin_sync_render = true
  } else {
    warning('PluginSync is not rendered: FACTER_PLUGIN_SYNC_URL or FACTER_PLUGIN_SYNC_API_CERT_SHA256 holds a character appsettings.json cannot carry; plugin sync stays off')
    $plugin_sync_render = false
  }

  file{'/netrisk/appsettings.json':
    ensure  => file,
    owner   => $user,
    content => epp('netrisk/backgroundJobs/appsettings.json.epp', {
      'server_url'                  => $netrisk_url,
      'server_logging'              => $server_logging,
      'plugin_sync_url'             => $plugin_sync_render ? { true => $plugin_sync_url, default => '' },
      'plugin_sync_api_cert_sha256' => $plugin_sync_render ? { true => $plugin_sync_api_cert_sha256, default => '' },
      'secret_master_key_managed'   => $secret_master_key_managed,})
  }
}
