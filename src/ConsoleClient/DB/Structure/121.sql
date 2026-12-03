-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- Security-key sign-in, spec S60, M70, T431 -- the account sign-in state, the key confirmation and the
-- insert-only security_key_events record. EF migration 20261203122652_SecurityKeySignInState.

-- An existing account keeps signing in with its password (0 = Password) and is not required to enrol.
ALTER TABLE `user` ADD COLUMN IF NOT EXISTS `sign_in_method` int(11) NOT NULL DEFAULT 0;

ALTER TABLE `user` ADD COLUMN IF NOT EXISTS `security_key_enrolment_required` tinyint(1) NOT NULL DEFAULT 0;

-- A credential registered before this version has no confirmed_at, so it is pending and cannot sign in (S60 D7).
ALTER TABLE `webauthn_credentials` ADD COLUMN IF NOT EXISTS `confirmed_at` datetime NULL;

ALTER TABLE `webauthn_credentials` ADD COLUMN IF NOT EXISTS `transports` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL;

ALTER TABLE `webauthn_credentials` ADD COLUMN IF NOT EXISTS `registered_by_id` int(11) NULL;

CREATE INDEX IF NOT EXISTS `idx_webauthn_credentials_registered_by_id` ON `webauthn_credentials` (`registered_by_id`);

ALTER TABLE `webauthn_credentials` ADD CONSTRAINT `fk_webauthn_credentials_registered_by_id` FOREIGN KEY IF NOT EXISTS (`registered_by_id`) REFERENCES `user` (`value`) ON DELETE SET NULL;

-- Every reference sets null, so an event outlives the user, the administrator and the credential it names.
CREATE TABLE IF NOT EXISTS `security_key_events` (
    `id` bigint(20) NOT NULL AUTO_INCREMENT,
    `created_at` datetime NOT NULL,
    `event_type` int(11) NOT NULL,
    `user_id` int(11) NULL,
    `actor_user_id` int(11) NULL,
    `actor` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `credential_id` int(11) NULL,
    `client_address` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
    `detail` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `fk_security_key_events_actor_user_id` FOREIGN KEY (`actor_user_id`) REFERENCES `user` (`value`) ON DELETE SET NULL,
    CONSTRAINT `fk_security_key_events_credential_id` FOREIGN KEY (`credential_id`) REFERENCES `webauthn_credentials` (`id`) ON DELETE SET NULL,
    CONSTRAINT `fk_security_key_events_user_id` FOREIGN KEY (`user_id`) REFERENCES `user` (`value`) ON DELETE SET NULL
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE INDEX IF NOT EXISTS `idx_security_key_events_actor_user_id` ON `security_key_events` (`actor_user_id`);

CREATE INDEX IF NOT EXISTS `idx_security_key_events_credential_id` ON `security_key_events` (`credential_id`);

CREATE INDEX IF NOT EXISTS `idx_security_key_events_user_id_created_at` ON `security_key_events` (`user_id`, `created_at`);
