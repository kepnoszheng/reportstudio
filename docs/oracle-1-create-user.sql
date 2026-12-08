-- 用一个干净的测试账号，别碰医院的真实 schema。
-- 以 DBA 身份执行：sqlplus / as sysdba @oracle-1-create-user.sql

set echo off
whenever sqlerror continue

drop user risdemo cascade;

create user risdemo identified by risdemo
  default tablespace users;

grant create session, create table, create view to risdemo;
grant unlimited tablespace to risdemo;

prompt ==== 用户 risdemo 已创建（密码 risdemo）====
exit
