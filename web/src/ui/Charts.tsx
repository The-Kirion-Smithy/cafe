import {money} from '../qualification-api';

export interface BarDatum{
  label:string;
  value:number;
  tone?:'primary'|'accent'|'warn'|'danger'|'neutral';
  detail?:string;
  onClick?:()=>void;
}

const TONE_COLOR:Record<NonNullable<BarDatum['tone']>,string>={
  primary:'#1e4d3b',
  accent:'#245581',
  warn:'#b45309',
  danger:'#991b1b',
  neutral:'#6b7280',
};

/**
 * Authoritative horizontal bar comparison chart in PHP centavos.
 * Renders accessible labels, direct tabular values, and truthful empty state.
 */
export function CurrencyBarChart({
  title,
  subtitle,
  items,
  reconciliationNote,
  emptyMessage='No posted monetary figures for this filter.',
}:{
  title:string;
  subtitle?:string;
  items:BarDatum[];
  reconciliationNote?:string;
  emptyMessage?:string;
}){
  const nonZero=items.some(i=>i.value!==0);
  const maxAbs=Math.max(1,...items.map(i=>Math.abs(i.value)));

  return (
    <section className="chart-card" aria-label={title}>
      <div className="chart-head">
        <div>
          <h4>{title}</h4>
          {subtitle&&<p className="muted">{subtitle}</p>}
        </div>
        <span className="pill">Currency: PHP (₱)</span>
      </div>
      {!items.length||!nonZero?(
        <p className="muted" role="status">{emptyMessage}</p>
      ):(
        <div className="chart-bars" role="list">
          {items.map(item=>{
            const pct=Math.max(item.value===0?0:4,Math.round((Math.abs(item.value)/maxAbs)*100));
            const color=TONE_COLOR[item.tone??'primary'];
            const content=(
              <>
                <div className="chart-bar-meta">
                  <span className="chart-bar-label">{item.label}{item.detail?` · ${item.detail}`:''}</span>
                  <strong className="mono-num">{money(item.value)}</strong>
                </div>
                <div className="chart-bar-track" aria-hidden="true">
                  <div className="chart-bar-fill" style={{width:`${pct}%`,background:color}}/>
                </div>
              </>
            );
            return item.onClick?(
              <button key={item.label} type="button" className="chart-bar-row chart-bar-clickable" onClick={item.onClick}>
                {content}
              </button>
            ):(
              <div key={item.label} className="chart-bar-row" role="listitem">
                {content}
              </div>
            );
          })}
        </div>
      )}
      {reconciliationNote&&<p className="chart-reconcile">{reconciliationNote}</p>}
    </section>
  );
}

/**
 * Two-segment or multi-segment proportional SVG composition ring + accessible legend.
 */
export function CompositionChart({
  title,
  subtitle,
  segments,
  totalLabel='Total',
  reconciliationNote,
  emptyMessage='No recorded activity to break down.',
}:{
  title:string;
  subtitle?:string;
  segments:{label:string;value:number;color:string}[];
  totalLabel?:string;
  reconciliationNote?:string;
  emptyMessage?:string;
}){
  const positive=segments.filter(s=>s.value>0);
  const total=positive.reduce((sum,s)=>sum+s.value,0);
  const radius=46;
  const circumference=2*Math.PI*radius;
  let offset=0;

  return (
    <section className="chart-card" aria-label={title}>
      <div className="chart-head">
        <div>
          <h4>{title}</h4>
          {subtitle&&<p className="muted">{subtitle}</p>}
        </div>
        <span className="pill">Share by PHP</span>
      </div>
      {total<=0?(
        <p className="muted" role="status">{emptyMessage}</p>
      ):(
        <div className="chart-donut-wrap">
          <svg
            viewBox="0 0 120 120"
            className="chart-donut-svg"
            role="img"
            aria-label={`${title}: ${totalLabel} ${money(total)}`}
          >
            <circle cx="60" cy="60" r={radius} fill="none" stroke="#e5dfd3" strokeWidth="16"/>
            {positive.map(seg=>{
              const len=(seg.value/total)*circumference;
              const dash=`${len} ${circumference}`;
              const dashOffset=-offset;
              offset+=len;
              return (
                <circle
                  key={seg.label}
                  cx="60"
                  cy="60"
                  r={radius}
                  fill="none"
                  stroke={seg.color}
                  strokeWidth="16"
                  strokeDasharray={dash}
                  strokeDashoffset={dashOffset}
                  transform="rotate(-90 60 60)"
                />
              );
            })}
          </svg>
          <div className="chart-legend">
            <div className="chart-legend-total">
              <span>{totalLabel}</span>
              <strong className="mono-num">{money(total)}</strong>
            </div>
            {positive.map(seg=>{
              const pct=((seg.value/total)*100).toFixed(1);
              return (
                <div key={seg.label} className="chart-legend-row">
                  <span className="chart-swatch" style={{background:seg.color}} aria-hidden="true"/>
                  <span className="chart-legend-label">{seg.label}</span>
                  <span className="mono-num">{money(seg.value)} ({pct}%)</span>
                </div>
              );
            })}
          </div>
        </div>
      )}
      {reconciliationNote&&<p className="chart-reconcile">{reconciliationNote}</p>}
    </section>
  );
}

/**
 * Chronological SVG bar chart for closed-shift / business-date trend with exact value labels.
 */
export function TrendBarChart({
  title,
  subtitle,
  points,
  primaryLabel='Counted cash',
  secondaryLabel='Expected cash',
  reconciliationNote,
  emptyMessage='No dated trend records available for this period.',
}:{
  title:string;
  subtitle?:string;
  points:{label:string;primaryValue:number;secondaryValue?:number;tooltip?:string}[];
  primaryLabel?:string;
  secondaryLabel?:string;
  reconciliationNote?:string;
  emptyMessage?:string;
}){
  const maxVal=Math.max(1,...points.map(p=>Math.max(p.primaryValue,0)));
  const totalPrimary=points.reduce((a,p)=>a+p.primaryValue,0);

  return (
    <section className="chart-card" aria-label={title}>
      <div className="chart-head">
        <div>
          <h4>{title}</h4>
          {subtitle&&<p className="muted">{subtitle}</p>}
        </div>
        {points.length>0&&<strong className="mono-num">{money(totalPrimary)} total</strong>}
      </div>
      {!points.length?(
        <p className="muted" role="status">{emptyMessage}</p>
      ):(
        <div className="chart-trend-scroll" tabIndex={0} role="region" aria-label={title}>
          <div className="chart-trend-grid" style={{gridTemplateColumns:`repeat(${points.length}, minmax(72px, 1fr))`}}>
            {points.map((pt,idx)=>{
              const h=Math.max(pt.primaryValue>0?8:2,Math.round((Math.max(0,pt.primaryValue)/maxVal)*100));
              const secH=typeof pt.secondaryValue==='number'&&pt.primaryValue>0
                ?Math.min(h,Math.round((Math.max(0,pt.secondaryValue)/pt.primaryValue)*h))
                :0;
              return (
                <div key={`${pt.label}-${idx}`} className="chart-trend-col" title={pt.tooltip??`${pt.label}: ${money(pt.primaryValue)}`}>
                  <span className="chart-trend-val mono-num">{money(pt.primaryValue)}</span>
                  <div className="chart-trend-well" aria-hidden="true">
                    <div className="chart-trend-bar" style={{height:`${h}%`}}>
                      {secH>0&&<div className="chart-trend-bar-sub" style={{height:`${Math.round((secH/h)*100)}%`}}/>}
                    </div>
                  </div>
                  <span className="chart-trend-lbl">{pt.label}</span>
                </div>
              );
            })}
          </div>
          {points.some(p=>typeof p.secondaryValue==='number')&&(
            <div className="chart-trend-key">
              <span><span className="chart-swatch" style={{background:'#1e4d3b'}} aria-hidden="true"/> {primaryLabel}</span>
              <span><span className="chart-swatch" style={{background:'#4b8a6f'}} aria-hidden="true"/> {secondaryLabel}</span>
            </div>
          )}
        </div>
      )}
      {reconciliationNote&&<p className="chart-reconcile">{reconciliationNote}</p>}
    </section>
  );
}
