# S57 (T400): FACTER_PLUGIN_SYNC_URL and FACTER_PLUGIN_SYNC_API_CERT_SHA256, not secrets; absent means sync off.
$plugin_sync_url_final = $facts['plugin_sync_url'] ? { undef => '', default => String($facts['plugin_sync_url']) }
$plugin_sync_api_cert_sha256_final = $facts['plugin_sync_api_cert_sha256'] ? {
  undef   => '',
  default => String($facts['plugin_sync_api_cert_sha256']),
}

# S57 (T405): FACTER_SECRET_MASTER_KEY_MANAGED=true reads the master key only from its mounted file; absent is today's chain.
$secret_master_key_managed_final = "${facts['secret_master_key_managed']}" == 'true'



if $dbserver == undef {
  fail('dbserver is not defined')
}
if $dbuser == undef {
  fail('dbuser is not defined')
}
if $dbport == undef {
  fail('dbport is not defined')
}
if $dbpassword == undef {
  fail('dbpassword is not defined')
}
if $dbschema == undef {
  fail('dbschema is not defined')
}

file{'/var/log/netrisk':
  ensure => 'directory',
  mode => '755',
  owner => $netrisk_user,
  recurse => true,
}


# This file will do the initial configuration of netrisk and start the service
class { 'netrisk::backgroundjobs':
  netrisk_url  => $netrisk_url,
  dbserver   => $dbserver,
  dbuser     => $dbuser,
  dbport     => Integer($dbport),
  dbpassword => $dbpassword,
  dbschema   => $dbschema,
  user                    => $netrisk_user,
  uid                     => $netrisk_uid,
  plugin_sync_url             => $plugin_sync_url_final,
  plugin_sync_api_cert_sha256 => $plugin_sync_api_cert_sha256_final,
  secret_master_key_managed   => $secret_master_key_managed_final,
}

