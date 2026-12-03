-- Runs once when the local Postgres container is first created.
-- The apps connect as commerce_app: NOT a superuser and NOT the table owner,
-- so Postgres row-level security applies to every query they run.
-- Migrations run as the admin user (commerce), which owns the tables.
CREATE ROLE commerce_app LOGIN PASSWORD 'commerce_app_dev_only' NOSUPERUSER NOBYPASSRLS;
GRANT CONNECT ON DATABASE commerce TO commerce_app;
