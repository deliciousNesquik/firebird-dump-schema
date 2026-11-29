-- A dialect-1 database: what tools/live-check/seed.sql cannot show on its own.
--
-- The database's SQL dialect is the one fact of it that only MON$DATABASE carries, and a dialect-1
-- database stores its DATE as a timestamp and its NUMERIC as a double. The "=" spelling of a default —
-- what an InterBase-born database keeps in RDB$DEFAULT_SOURCE — is still a parameter's on Firebird 5.0.3,
-- but the server refuses it for a column's or a domain's even in dialect 1 ("Token unknown - ="), so
-- those are written with DEFAULT here. This makes a small database in dialect 1, for live-check to read:
--
--   isql -user SYSDBA -password masterkey -i tools/live-check/seed-dialect1.sql
--   live-check 'localhost/30550:livecheck_d1' --user SYSDBA --dump
--
-- Expect "database 1 dialect 1", the parameter's default without its "=", and the DATE column typed 35.

SET NAMES UTF8;
SET SQL DIALECT 1;

CREATE DATABASE 'localhost/30550:livecheck_d1' USER SYSDBA PASSWORD 'masterkey';

CREATE DOMAIN LC_D1_INT AS INTEGER DEFAULT 5;
CREATE DOMAIN LC_D1_STR AS VARCHAR(10) DEFAULT 'd';
CREATE DOMAIN LC_D1_CHK AS INTEGER CHECK (VALUE > 0);

CREATE TABLE LC_D1_TABLE (
    A INTEGER DEFAULT 1,
    B VARCHAR(10) DEFAULT 'x',
    C INTEGER NOT NULL PRIMARY KEY,
    D NUMERIC(10,2) DEFAULT 2.5,
    E LC_D1_INT,
    F DATE DEFAULT '12.31.2000',
    G LC_D1_STR DEFAULT 'y'
);
COMMENT ON TABLE LC_D1_TABLE IS 'dialect 1';
COMMENT ON COLUMN LC_D1_TABLE.A IS 'a column with a default';

CREATE GENERATOR LC_D1_GEN;
CREATE EXCEPTION LC_D1_EX 'dialect one';
CREATE VIEW LC_D1_VIEW AS SELECT A, B FROM LC_D1_TABLE;

SET TERM ^ ;
CREATE PROCEDURE LC_D1_PROC (B INTEGER, A INTEGER = 3) RETURNS (R INTEGER)
AS
BEGIN
    R = :A + :B;
    SUSPEND;
END^
SET TERM ; ^

GRANT SELECT ON LC_D1_TABLE TO PUBLIC;
COMMIT;
QUIT;
