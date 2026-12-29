-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- T716 (S83, M112) -- the route a scanner's traceroute reported for a host, one row per hop. EF migration
-- 20261229205549_HostRouteHops.

CREATE TABLE IF NOT EXISTS `host_route_hops` (
    `id` int(11) NOT NULL AUTO_INCREMENT,
    `host_id` int(11) NOT NULL,
    `source` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `hop_index` int(11) NOT NULL,
    `hop_ip` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `created_at` datetime NOT NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `fk_host_route_hops_host_id` FOREIGN KEY (`host_id`) REFERENCES `hosts` (`Id`) ON DELETE CASCADE
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE INDEX IF NOT EXISTS `idx_host_route_hops_hop_ip` ON `host_route_hops` (`hop_ip`);

CREATE UNIQUE INDEX IF NOT EXISTS `uq_host_route_hops_host_id_source_hop_index` ON `host_route_hops` (`host_id`, `source`, `hop_index`);
