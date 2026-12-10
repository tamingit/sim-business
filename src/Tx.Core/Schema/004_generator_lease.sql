-- Only one app instance may run the generator against a database at a time.
alter table app.generator_state add column lease_owner text;
alter table app.generator_state add column lease_until timestamptz;
