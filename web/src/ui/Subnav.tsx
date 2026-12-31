import {useRef,type KeyboardEvent,type ReactNode} from 'react';

export interface SubnavDestination{
  id:string;
  label:string;
  badge?:string|number;
}

export interface SubnavCategory{
  id:string;
  label:string;
  badge?:string|number;
  items:SubnavDestination[];
}

/**
 * FR-UX-01 canonical 2-tier workspace navigation:
 * - Level 2 (Secondary): Category tabs with keyboard arrow support, border/underline indicator & scrollable single row.
 * - Level 3 (Tertiary): Unmistakably clickable destination pills with active state, hover/focus contrast & wrapping.
 * - Always synchronized to `#/<baseRoute>/<destId>` so browser history and breadcrumbs remain accurate.
 */
export function Subnav({
  categories,
  activeId,
  baseRoute,
  onSelect,
  ariaLabel,
  action,
}:{
  categories:SubnavCategory[];
  activeId:string;
  baseRoute:string;
  onSelect:(destId:string)=>void;
  ariaLabel:string;
  action?:ReactNode;
}){
  const tabListRef=useRef<HTMLDivElement>(null);
  const activeCat=categories.find(c=>c.items.some(i=>i.id===activeId))??categories[0];
  const currentId=activeCat?.items.some(i=>i.id===activeId)?activeId:(activeCat?.items[0]?.id??'');

  function go(destId:string){
    const target=`#/${baseRoute}/${destId}`;
    if(location.hash!==target)location.hash=target;
    onSelect(destId);
  }

  function onTabKeyDown(e:KeyboardEvent<HTMLDivElement>){
    const idx=categories.findIndex(c=>c.id===activeCat?.id);
    if(idx<0)return;
    let next=-1;
    if(e.key==='ArrowRight')next=(idx+1)%categories.length;
    else if(e.key==='ArrowLeft')next=(idx-1+categories.length)%categories.length;
    else if(e.key==='Home')next=0;
    else if(e.key==='End')next=categories.length-1;
    if(next>=0){
      e.preventDefault();
      const targetCat=categories[next];
      const destId=targetCat?.items[0]?.id??'';
      if(destId){
        go(destId);
        window.requestAnimationFrame(()=>{
          const btn=tabListRef.current?.querySelector<HTMLButtonElement>(`button[data-cat-id="${targetCat.id}"]`);
          btn?.focus();
          btn?.scrollIntoView({block:'nearest',inline:'nearest'});
        });
      }
    }
  }

  const hasSubrow=!!(activeCat&&activeCat.items.length>1);

  return (
    <div className="subnav-shell" role="navigation" aria-label={ariaLabel}>
      <div className={'subnav-cat-row'+(hasSubrow?' has-subrow':'')}>
        <div
          ref={tabListRef}
          className="ws-tablist"
          role="tablist"
          aria-label={ariaLabel.toLowerCase().endsWith('sections')?ariaLabel:`${ariaLabel} sections`}
          onKeyDown={onTabKeyDown}
        >
          {categories.map(cat=>{
            const isActive=cat.id===activeCat?.id;
            const targetDest=cat.items.some(i=>i.id===currentId)?currentId:(cat.items[0]?.id??'');
            return (
              <button
                key={cat.id}
                type="button"
                role="tab"
                data-cat-id={cat.id}
                aria-selected={isActive}
                tabIndex={isActive?0:-1}
                className="ws-tab"
                onClick={()=>go(targetDest)}
              >
                <span>{cat.label}</span>
                {cat.badge!==undefined&&cat.badge!==''&&cat.badge!==0&&(
                  <span className="ws-tab-badge">{cat.badge}</span>
                )}
              </button>
            );
          })}
        </div>
        {action&&<div className="subnav-action">{action}</div>}
      </div>
      {activeCat&&activeCat.items.length>1&&(
        <div className="subnav-dest-row" aria-label={`${activeCat.label} tools`}>
          {activeCat.items.map(item=>{
            const selected=item.id===currentId;
            return (
              <a
                key={item.id}
                href={`#/${baseRoute}/${item.id}`}
                className={'subnav-dest-pill'+(selected?' active':'')}
                aria-current={selected?'page':undefined}
                onClick={e=>{e.preventDefault();go(item.id);}}
              >
                <span>{item.label}</span>
                {item.badge!==undefined&&item.badge!==''&&item.badge!==0&&(
                  <span className="ws-tab-badge">{item.badge}</span>
                )}
              </a>
            );
          })}
        </div>
      )}
    </div>
  );
}
