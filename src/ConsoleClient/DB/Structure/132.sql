-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- S69 (M81, T528) -- vulnerability_filter_views, the saved views of the findings list. EF migration
-- 20261215115609_VulnerabilityFilterViews.
--
-- A view keeps the list filter and the search text of one owner, who alone edits and deletes it; a shared one is read
-- by everybody who reads findings, and writing one needs the vulnerabilities_share_views permission (Data/132.sql).
-- At most one default per owner, kept so by the service in the save that sets it. CASCADE: a view is a preference of
-- its owner and means nothing without them.

CREATE TABLE IF NOT EXISTS `vulnerability_filter_views` (
    `id` int(11) NOT NULL AUTO_INCREMENT,
    `name` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `filter` varchar(4000) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `search_text` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
    `is_shared` tinyint(1) NOT NULL,
    `is_default` tinyint(1) NOT NULL,
    `owner_id` int(11) NOT NULL,
    `created_at` datetime NOT NULL,
    `updated_at` datetime NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `fk_vulnerability_filter_views_owner_id` FOREIGN KEY (`owner_id`) REFERENCES `user` (`value`) ON DELETE CASCADE
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE INDEX IF NOT EXISTS `idx_vulnerability_filter_views_is_shared` ON `vulnerability_filter_views` (`is_shared`);

CREATE INDEX IF NOT EXISTS `idx_vulnerability_filter_views_owner_id` ON `vulnerability_filter_views` (`owner_id`);
