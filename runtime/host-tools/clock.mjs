// Ground calendar answers in the operating-system clock and the Gregorian calendar.
export function getSystemTime(value = {}) {
  const now = new Date(), timeZone = value.timeZone ?? Intl.DateTimeFormat().resolvedOptions().timeZone;
  const parts = new Intl.DateTimeFormat('en-GB', { timeZone, year:'numeric', month:'2-digit', day:'2-digit', hour:'2-digit', minute:'2-digit', second:'2-digit', hourCycle:'h23' }).formatToParts(now);
  const part = name => parts.find(item => item.type === name).value;
  const weekday = (date, zone, language) => new Intl.DateTimeFormat(language, { timeZone:zone, weekday:'long' }).format(date);
  const result = { source:'operating_system_clock', utc:now.toISOString(), timeZone,
    localDate:part('year')+'-'+part('month')+'-'+part('day'), localTime:part('hour')+':'+part('minute')+':'+part('second'),
    weekday:weekday(now,timeZone,'en-US'), weekdayZh:weekday(now,timeZone,'zh-CN') };
  if (value.date !== undefined) {
    if (typeof value.date !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(value.date)) throw new Error('日期格式应为YYYY-MM-DD。');
    const date = new Date(value.date+'T12:00:00Z');
    if (!Number.isFinite(date.getTime()) || date.toISOString().slice(0,10) !== value.date) throw new Error('公历日期不存在。');
    result.calendar = { date:value.date, weekday:weekday(date,'UTC','en-US'), weekdayZh:weekday(date,'UTC','zh-CN') };
  }
  const baseText=value.date??result.localDate, base=new Date(baseText+'T12:00:00Z');
  const describe=date=>{if(date.getUTCFullYear()<1||date.getUTCFullYear()>9999)throw new Error('计算日期超出公历0001至9999年范围。');return {date:date.toISOString().slice(0,10),weekday:weekday(date,'UTC','en-US'),weekdayZh:weekday(date,'UTC','zh-CN')};};
  if(value.offsetDays!==undefined){if(!Number.isInteger(value.offsetDays)||Math.abs(value.offsetDays)>366000)throw new Error('offsetDays须为-366000到366000的整数。');const date=new Date(base);date.setUTCDate(date.getUTCDate()+value.offsetDays);result.calculation={baseDate:baseText,offsetDays:value.offsetDays,...describe(date)};}
  if(value.endDate!==undefined){const end=getSystemTime({date:value.endDate});result.difference={baseDate:baseText,endDate:end.calendar.date,days:Math.round((new Date(end.calendar.date+'T12:00:00Z')-base)/86400000),convention:'end minus base, calendar days; excludes start date'};}
  if(value.weekday!==undefined){if(!Number.isInteger(value.weekday)||value.weekday<1||value.weekday>7||!Number.isInteger(value.weekOffset??0)||Math.abs(value.weekOffset??0)>52000)throw new Error('weekday须为1（周一）到7（周日）；weekOffset须为有界整数。');const date=new Date(base),current=date.getUTCDay()||7;date.setUTCDate(date.getUTCDate()+value.weekday-current+(value.weekOffset??0)*7);result.week={baseDate:baseText,weekStartsOn:'Monday',...describe(date)};}
  return result;
}
