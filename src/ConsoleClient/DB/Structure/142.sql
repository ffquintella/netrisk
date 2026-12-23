-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- T596 (S77, S82 N8, M110) -- the client networks an API token is accepted from. EF migration
-- 20261222230000_ApiTokenAllowedNetworks.

-- Canonical CIDR ranges joined by commas (at most 20). NULL is "no restriction": every token that
-- exists when this runs keeps working from wherever it worked before.
ALTER TABLE `api_tokens` ADD COLUMN IF NOT EXISTS `allowed_networks` varchar(1024) NULL;
