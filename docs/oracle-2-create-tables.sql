-- 一套"厂商风格"的 RIS 表：表名大写、字段带下划线、布尔用 CHAR(1)、时间用 DATE。
-- 故意不用标准字段名，用来验证 ReportBox 的自动识别能不能猜中。
-- 以 risdemo 身份执行：sqlplus risdemo/risdemo@127.0.0.1:1521/spectra @oracle-2-create-tables.sql

set echo off
whenever sqlerror exit sql.sqlcode

begin execute immediate 'drop table report purge'; exception when others then null; end;
/
begin execute immediate 'drop table exam purge';   exception when others then null; end;
/
begin execute immediate 'drop table doctor purge'; exception when others then null; end;
/
begin execute immediate 'drop table dept purge';   exception when others then null; end;
/

create table dept (
  id        number(10) primary key,
  name      varchar2(50)
);

create table doctor (
  id        number(10) primary key,
  name      varchar2(50),
  dept_id   number(10)
);

create table exam (
  id            number(10) primary key,
  exam_no       varchar2(30),
  patient_name  varchar2(50),
  gender        varchar2(4),
  age           number(3),
  modality      varchar2(10),
  dept_id       number(10),
  is_emergency  char(1),
  exam_time     date
);

create table report (
  id               number(10) primary key,
  exam_id          number(10),
  author_id        number(10),
  auditor_id       number(10),
  status           varchar2(10),
  is_positive      char(1),
  is_consultation  char(1),
  is_double_sign   char(1),
  modify_count     number(3),
  write_minutes    number(6),
  submit_time      date,
  audit_time       date
);

insert into dept
select 1, '放射科' from dual union all
select 2, '门诊'   from dual union all
select 3, '骨科'   from dual union all
select 4, '急诊科' from dual union all
select 5, '体检中心' from dual;

insert into doctor
select 1, '周晓阳', 1 from dual union all
select 2, '李静',   1 from dual union all
select 3, '陈磊',   1 from dual union all
select 4, '赵德明', 1 from dual union all
select 5, '王强',   1 from dual;

-- 60 条检查，分布在最近 28 天
insert into exam
select level,
       'EX' || lpad(level, 4, '0'),
       '患者' || level,
       case when mod(level, 2) = 0 then '男' else '女' end,
       20 + mod(level * 7, 60),
       case mod(level, 3) when 0 then 'CT' when 1 then 'MR' else 'DR' end,
       mod(level, 5) + 1,
       case when mod(level, 7) = 0 then '1' else '0' end,
       trunc(sysdate) - mod(level, 28) - (8 + mod(level * 3, 10)) / 24
from dual connect by level <= 60;

-- 50 份报告：提交时间 = 检查时间 + write_minutes，保证时长算得出来
insert into report
select level,
       level,
       mod(level, 4) + 1,
       5,
       '已审核',
       case when mod(level, 3) = 0 then '1' else '0' end,
       '0',
       '0',
       mod(level, 5),
       60 + mod(level * 11, 120),
       trunc(sysdate) - mod(level, 28) - (8 + mod(level * 3, 10)) / 24
         + (60 + mod(level * 11, 120)) / 1440,
       trunc(sysdate) - mod(level, 28) - (8 + mod(level * 3, 10)) / 24
         + (60 + mod(level * 11, 120)) / 1440 + 30 / 1440
from dual connect by level <= 50;

commit;

prompt ==== 建表完成 ====
select (select count(*) from exam) as exams, (select count(*) from report) as reports from dual;
exit
