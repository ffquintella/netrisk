-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- T718 (S83, M112) -- links drawn by hand between two declared subnets. EF migration 20261229210326_NetworkSegmentLinks.

CREATE TABLE IF NOT EXISTS `network_segment_links` (
    `id` int(11) NOT NULL AUTO_INCREMENT,
    `from_segment_id` int(11) NOT NULL,
    `to_segment_id` int(11) NOT NULL,
    `created_at` datetime NOT NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `fk_network_segment_links_from_segment_id` FOREIGN KEY (`from_segment_id`) REFERENCES `network_segments` (`id`) ON DELETE CASCADE,
    CONSTRAINT `fk_network_segment_links_to_segment_id` FOREIGN KEY (`to_segment_id`) REFERENCES `network_segments` (`id`) ON DELETE CASCADE
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE INDEX IF NOT EXISTS `idx_network_segment_links_to_segment_id` ON `network_segment_links` (`to_segment_id`);

CREATE UNIQUE INDEX IF NOT EXISTS `uq_network_segment_links_from_segment_id_to_segment_id` ON `network_segment_links` (`from_segment_id`, `to_segment_id`);
