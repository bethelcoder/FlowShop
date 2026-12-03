-- Runs once when the local Postgres container is first created.
-- The apps connect as flowshop_app: NOT a superuser and NOT the table owner,
-- so Postgres row-level security applies to every query they run.
-- Migrations run as the admin user (flowshop), which owns the tables.
CREATE ROLE flowshop_app LOGIN PASSWORD 'flowshop_app_dev_only' NOSUPERUSER NOBYPASSRLS;
GRANT CONNECT ON DATABASE flowshop TO flowshop_app;
