-- 在备份并切换为已移除本字段的应用后，指定目标数据库显式执行。
-- 先归档本字段的页面引用和列配置，再删除物理列，可在相同库重跑。
START TRANSACTION;

UPDATE config_page_column AS page_column
-- YZP 的旧关联 ID 可能是文本，按字符串精确匹配以保留超过 JS 安全整数的末位。
JOIN config_column AS column_config ON CAST(column_config.id AS CHAR) = CAST(page_column.config_column_id AS CHAR)
SET page_column.delete_no = CURRENT_TIMESTAMP
WHERE column_config.id = 1671100311329144834
  AND CAST(column_config.config_table_id AS CHAR) = '6191173858623488'
  AND CAST(column_config.yz_project_id AS CHAR) = '1608097412978577409'
  AND column_config.column_name = 'is_no_check'
  AND CAST(page_column.yz_project_id AS CHAR) = '1608097412978577409'
  AND page_column.delete_no IS NULL;

UPDATE config_column
SET delete_no = CURRENT_TIMESTAMP
WHERE id = 1671100311329144834
  AND CAST(config_table_id AS CHAR) = '6191173858623488'
  AND CAST(yz_project_id AS CHAR) = '1608097412978577409'
  AND column_name = 'is_no_check'
  AND delete_no IS NULL;

COMMIT;

-- MySQL DDL 会隐式提交。旧版本的宿主在建表或读取时仍然引用此列。
SET @remove_page_bypass_sql = IF(EXISTS (
    SELECT 1
    FROM information_schema.columns
    WHERE table_schema = DATABASE()
      AND table_name = 'config_page'
      AND column_name = 'is_no_check'
), 'ALTER TABLE config_page DROP COLUMN is_no_check', 'DO 0');
PREPARE remove_page_bypass FROM @remove_page_bypass_sql;
EXECUTE remove_page_bypass;
DEALLOCATE PREPARE remove_page_bypass;
SET @remove_page_bypass_sql = NULL;
