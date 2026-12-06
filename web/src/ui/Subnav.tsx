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
 * Shallow 2-level task navigation matching Issue #57's canonical IA:
 * Category bar -> Destination pills (hidden when a category has a single destination).
 * Synced to hash routes so Browser Back/Forward & breadcrumbs work naturally.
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
  action?:React.ReactNode;
}){
  const activeCat=categories.find(c=>c.items.some(i=>i.id===activeId))??categories[0];
  const currentId=activeCat?.items.some(i=>i.id===activeId)?activeId:(activeCat?.items[0]?.id??'');

  function go(destId:string){
    const target=`#/${baseRoute}/${destId}`;
    if(location.hash!==target)location.hash=target;
    onSelect(destId);
  }

  return (
    <div className="subnav-shell" role="navigation" aria-label={ariaLabel}>
      <div className="subnav-cat-row">
        <div className="ws-tablist" role="tablist" aria-label={`${ariaLabel} categories`}>
          {categories.map(cat=>{
            const isActive=cat.id===activeCat?.id;
            const targetDest=cat.items.some(i=>i.id===currentId)?currentId:(cat.items[0]?.id??'');
            return (
              <button
                key={cat.id}
                type="button"
                role="tab"
                aria-selected={isActive}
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
        <div className="subnav-dest-row" aria-label={`${activeCat.label} destinations`}>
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
