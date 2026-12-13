"""Exercise the dashboard filters in a temporary test page with the same records."""
from pathlib import Path
import sys
original,target=map(Path,sys.argv[1:3])
s=original.read_text()
code=r"""
<script>
const check=(condition,token)=>{if(!condition)throw Error(token)}
try{
 let groups=0,draws=0,rowCount=0
 for(const n of ["10","11"]){
  el('runtime').value=n
  selectRuntime()
  check(el('pair').querySelectorAll('optgroup').length===(n==='10'?7:8),'groups')
  const choices=[...el('pair').options]
  check(choices.filter(o=>series[+o.value][2].startsWith('HTTP warmup')).length===3,'warmup choices')
  for(const option of choices){
   el('pair').value=option.value
   selectPair()
   if(series[+option.value][2].startsWith('HTTP warmup')){
    check(el('hash').textContent==='265c075' && el('context').textContent.includes('two seconds'),'warmup')
   }
   groups++
   for(let j=0;j<3;j++){
    if(el('mode').options[2-j].disabled)continue
    draws++
    el('mode').value=j
    render()
    const matched=series[+option.value][1].startsWith('matched'), count=matched?28:38
    rowCount+=count
    check(visible.length===count && document.querySelectorAll('.item').length===count,'cases')
    check(!el('results').textContent.match(/undefined|NaN|Infinity/),'invalid')
    check(['less','more'].every(id=>el(id).textContent.endsWith(' / '+count)),'counts')
    el('suite').value='soap'
    render()
    check(visible.length===12,'soap')
    el('suite').value='addressing'
    render()
    check(visible.length===7,'SOAP 1.2')
    el('suite').value='corewcf'
    render()
    check(visible.length===5,'SOAP 1.1')
    el('suite').value='healthcare'
    render()
    check(visible.length===23,'healthcare')
    el('suite').value='mvc'
    render()
    check(visible.length===(matched?15:25),'mvc')
    el('suite').value=''
    el('search').value='iti55'
    render()
    check(visible.length===3,'iti55')
    el('reset').click()
   }
  }
 }
 const card=document.querySelector('.item .expand')
 card.click()
 check(document.querySelectorAll('.child').length===1,'detail')
 check(document.querySelectorAll('.child table td').length===12,'detail count')
 const example={a:[1048576,1500],b:[524288,2000]}
 check(pressure(example,1000)==='Estimated allocations · 1,000.000 → 500.000 MiB/s (500.000 MiB/s less).','units')
 check(pressure(example,1700).includes('exceeds'),'over capacity')
 const input=document.querySelector('.budget input')
 const projected=()=>document.querySelector('.budget output').textContent
 for(const rate of ['','0','-1','2500']){
  input.value=rate
  input.dispatchEvent(new Event('input',{bubbles:true}))
  check(projected()===pressure(visible[0],Number(rate)),'rate edit')
 }
 el('reset').click()
 document.querySelector('.item .expand').click()
 check(document.querySelector('.budget input').value==='1000','rate reset')
 const passed=document.createElement('div')
 passed.textContent='PASS   '+groups+' comparisons · '+draws+' tables · '+rowCount+' rows'
 passed.style.cssText='display:block;margin:6px 0;padding:10px;background:#12685f;color:white'
 document.body.prepend(passed)
} catch(error) {document.body.textContent='FAIL '+error.message}
</script>"""
assert s.count('</body>')==1
with target.open('x') as f:f.write(s.replace('</body>',code+'</body>'))
