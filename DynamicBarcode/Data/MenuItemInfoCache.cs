using System.Collections.Generic;
using System.Linq;
using Micros.PosCore.Extensibility.DataStore;
using Micros.PosCore.Extensibility.DataStore.DbRecords;

namespace DynBarcode
{
    public class MenuItemInfoCache
    {
        private readonly Dictionary<string, MenuItemInfo> _items = new Dictionary<string, MenuItemInfo>();
        private readonly Dictionary<int, List<DbMenuItemDefinition>> _definitionsByMaster = new Dictionary<int, List<DbMenuItemDefinition>>();

        public void Load(DataStoreClient dataStore, int revCtrId)
        {
            _items.Clear();
            _definitionsByMaster.Clear();

            List<DbMenuItemDefinition> definitions = dataStore.ReadAllMenuItemDefinitions(revCtrId);
            if (definitions == null)
            {
                return;
            }

            foreach (DbMenuItemDefinition def in definitions)
            {
                if (!_definitionsByMaster.TryGetValue(def.MiMasterObjNum, out List<DbMenuItemDefinition> list))
                {
                    list = new List<DbMenuItemDefinition>();
                    _definitionsByMaster[def.MiMasterObjNum] = list;
                }

                list.Add(def);
            }
        }

        public MenuItemInfo GetByCode(string code)
        {
            return _items.TryGetValue(code, out MenuItemInfo item) ? item : null;
        }

        public MenuItemInfo GetOrLoadByCode(DataStoreClient dataStore, int revCtrId, string code)
        {
            if (string.IsNullOrEmpty(code))
            {
                return null;
            }

            if (_items.TryGetValue(code, out MenuItemInfo cached))
            {
                return cached;
            }

            if (dataStore == null || !long.TryParse(code, out long barcodeValue))
            {
                return null;
            }

            DbBarcode barcodeRec = dataStore.ReadBarcodeByCode(revCtrId, barcodeValue);
            if (barcodeRec == null || barcodeRec.MiMasterObjNum <= 0)
            {
                return null;
            }

            if (!_definitionsByMaster.TryGetValue(barcodeRec.MiMasterObjNum, out List<DbMenuItemDefinition> defs) || defs.Count == 0)
            {
                return null;
            }

            int targetDefSeq = barcodeRec.MiDefSeqNum > 0 ? barcodeRec.MiDefSeqNum : 1;
            DbMenuItemDefinition def = defs.FirstOrDefault(d => d.SequenceNum == targetDefSeq) ?? defs[0];

            decimal price = barcodeRec.Price;
            List<DbMenuItemPrice> prices = dataStore.ReadMenuItemPricesByDef(revCtrId, def.MenuItemDefID);
            if (prices != null && prices.Count > 0)
            {
                int targetPriceSeq = barcodeRec.MiPriceSeqNum > 0 ? barcodeRec.MiPriceSeqNum : 1;
                DbMenuItemPrice priceRec = prices.FirstOrDefault(p => p.SequenceNum == targetPriceSeq)
                    ?? prices.FirstOrDefault(p => p.SequenceNum == 1)
                    ?? prices[0];
                price = priceRec.Price;
            }

            DbMenuItemClass miClass = dataStore.ReadMenuItemClassByNum(revCtrId, def.MenuItemClassObjNum);

            MenuItemInfo item = new MenuItemInfo
            {
                Code = code,
                ObjectNumber = barcodeRec.MiMasterObjNum,
                Price = price,
                IsPeso = miClass != null && miClass.WeighedItem,
                IsOpen = miClass != null && miClass.Open,
                IsRefReq = miClass != null && miClass.RefReqd
            };

            _items[code] = item;
            return item;
        }

        public class MenuItemInfo
        {
            public string Code { get; set; }
            public int ObjectNumber { get; set; }
            public decimal Price { get; set; }
            public bool IsPeso { get; set; }
            public bool IsOpen { get; set; }
            public bool IsRefReq { get; set; }
        }
    }
}
