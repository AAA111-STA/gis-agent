// Exact rational arithmetic for basic calculations and compatible linear/area units.
const units = {m:['length','1'],km:['length','1000'],cm:['length','0.01'],mm:['length','0.001'],ft:['length','0.3048'],mi:['length','1609.344'],m2:['area','1'],km2:['area','1000000'],ha:['area','10000'],acre:['area','4046.8564224']};
const abs = value => value < 0n ? -value : value;
function fraction(n,d=1n) {
  if(d===0n)throw new Error('除数不能为0。');
  if(d<0n){n=-n;d=-d;} let a=abs(n),b=d;while(b){const rest=a%b;a=b;b=rest;}a=a||1n;
  n/=a;d/=a;if(abs(n).toString().length>4000||d.toString().length>4000)throw new Error('计算数值过大，请缩小范围。');return {n,d};
}
function operate(a,b,operator) {
  if(operator==='+')return fraction(a.n*b.d+b.n*a.d,a.d*b.d);
  if(operator==='-')return fraction(a.n*b.d-b.n*a.d,a.d*b.d);
  if(operator==='*')return fraction(a.n*b.n,a.d*b.d);
  if(operator==='/')return fraction(a.n*b.d,a.d*b.n);
  if(b.d!==1n||abs(b.n)>1000n)throw new Error('指数必须为-1000到1000之间的整数。');
  if(a.n===0n&&b.n===0n)throw new Error('0^0需要说明采用的数学约定，不能直接当作普通数值计算。');
  const exponent=abs(b.n);if(Math.max(abs(a.n).toString().length,a.d.toString().length)*Number(exponent)>4000)throw new Error('幂运算数值过大。');
  return b.n<0n?fraction(a.d**exponent,a.n**exponent):fraction(a.n**exponent,a.d**exponent);
}
function evaluate(expression) {
  if(typeof expression!=='string'||expression.length>2000)throw new Error('请输入不超过2000字符的算术表达式。');
  const tokens=[];let at=0;
  while(at<expression.length){if(/\s/.test(expression[at])){at++;continue;}
    const number=expression.slice(at).match(/^(?:\d+(?:\.\d*)?|\.\d+)(?:e[+-]?\d+)?/i);
    if(number){tokens.push(number[0]);at+=number[0].length;continue;}
    if(expression.slice(at,at+2)==='**'){tokens.push('^');at+=2;continue;}
    if('+-*/^()'.includes(expression[at])){tokens.push(expression[at++]);continue;}
    throw new Error('仅支持数字、科学计数法、括号及+ - * / ^；百分数请写成数值/100。');
  }
  let index=0;
  function atom(){if(tokens[index]==='('){index++;const value=sum();if(tokens[index++]!==')')throw new Error('括号不匹配。');return value;}
    const token=tokens[index++];if(!token||!/^\d|^\./.test(token))throw new Error('表达式缺少数值。');
    const [mantissa,power='0']=token.toLowerCase().split('e');const exponent=Number(power);if(Math.abs(exponent)>1000)throw new Error('科学计数法指数过大。');
    const decimals=(mantissa.split('.')[1]??'').length;const n=BigInt(mantissa.replace('.',''));const shift=exponent-decimals;
    return shift>=0?fraction(n*10n**BigInt(shift)):fraction(n,10n**BigInt(-shift));
  }
  function power(){const value=atom();if(tokens[index]!=='^')return value;index++;return operate(value,unary(),'^');}
  function unary(){if(tokens[index]==='+'||tokens[index]==='-'){const sign=tokens[index++],value=unary();return sign==='-'?fraction(-value.n,value.d):value;}return power();}
  function product(){let value=unary();while(tokens[index]==='*'||tokens[index]==='/'){const operator=tokens[index++];value=operate(value,unary(),operator);}return value;}
  function sum(){let value=product();while(tokens[index]==='+'||tokens[index]==='-'){const operator=tokens[index++];value=operate(value,product(),operator);}return value;}
  const result=sum();if(index!==tokens.length)throw new Error('表达式中存在多余或缺失的运算符。');return result;
}
function decimal(value) {
  if(value.n!==0n&&abs(value.n)*10n**20n<value.d){
    let exponent=abs(value.n).toString().length-value.d.toString().length;
    if(abs(value.n)*10n**BigInt(-exponent)<value.d)exponent--;
    const mantissa=decimal(fraction(value.n*10n**BigInt(-exponent),value.d));return {...mantissa,value:mantissa.value+'e'+exponent,fraction:value.n+'/'+value.d};
  }
  const scale=10n**20n,n=abs(value.n)*scale,remainder=n%value.d;
  let rounded=n/value.d;if(remainder*2n>=value.d)rounded++;
  const digits=rounded.toString().padStart(21,'0'),tail=digits.slice(-20).replace(/0+$/,'');
  return {value:(value.n<0n&&rounded!==0n?'-':'')+digits.slice(0,-20)+(tail?'.'+tail:''),exact:remainder===0n,fraction:value.n+'/'+value.d};
}
export function calculate(value) {
  if(value.expression!==undefined){const answer=decimal(evaluate(value.expression));return {source:'exact_rational_arithmetic',expression:value.expression,...answer,
    canonicalAnswer:value.expression+' = '+answer.value+(answer.exact?'（精确值）':'（近似值）'),...(!answer.exact&&{rounding:'rounded decimal representation; exact value is preserved in fraction'})};}
  const from=units[value.from],to=units[value.to];if(!from||!to)throw new Error('不支持该单位；角度与米不能使用固定系数通用换算。');
  if(from[0]!==to[0])throw new Error('不同量纲的单位不能直接换算。');
  const result=operate(operate(evaluate(value.value),evaluate(from[1]),'*'),evaluate(to[1]),'/');
  const answer=decimal(result);return {source:'exact_rational_unit_conversion',input:value.value,from:value.from,to:value.to,...answer,
    canonicalAnswer:value.value+' '+value.from+' = '+answer.value+' '+value.to+(answer.exact?'（精确值）':'（近似值）'),...(!answer.exact&&{rounding:'rounded decimal representation; exact value is preserved in fraction'})};
}
export function arithmeticTool(format) {
  return {name:'calculate',label:'计算与单位换算',description:'Compute arithmetic reliably with exact decimal/rational operations instead of mental guessing. Supports + - * / ^, parentheses and scientific notation. Percentages must use value/100. Or convert compatible length/area units using value, from and to. Never converts degrees to metres with a universal factor. Result value is exact when exact=true; otherwise it is rounded to 20 decimal places and fraction preserves the exact value.',executionMode:'sequential',
    parameters:{type:'object',properties:{expression:{type:'string'},value:{type:'string'},from:{type:'string',enum:Object.keys(units)},to:{type:'string',enum:Object.keys(units)}},oneOf:[{required:['expression']},{required:['value','from','to']}]},
    async execute(_id,args){return format(calculate(args));}};
}
