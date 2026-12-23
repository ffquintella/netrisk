-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- T689 (S82 D6, M110) -- an entity's tags, over the legacy tags / tags_taggees tables. EF migration
-- 20261222200000_SystemicEntityTags.

-- tags_taggees has never had a key (the model mapped it keyless, so nothing could write it through EF). A surrogate key,
-- numbered over any row that exists; the unique (tag_id, taggee_id, type) index stays the natural key.
ALTER TABLE `tags_taggees` ADD COLUMN IF NOT EXISTS `id` int(11) NOT NULL AUTO_INCREMENT PRIMARY KEY FIRST;

-- When a tag was created, in UTC, so the daily cap on new tags (systemic_api_max_new_tags_per_day) can count them. NULL
-- for every tag that predates the column: its creation time is unknown, and the cap counts only known ones.
ALTER TABLE `tags` ADD COLUMN IF NOT EXISTS `created_at` datetime NULL;

CREATE INDEX IF NOT EXISTS `idx_tags_created_at` ON `tags` (`created_at`);
