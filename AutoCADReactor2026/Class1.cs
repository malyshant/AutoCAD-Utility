// Class1.cs - ИТОГОВЫЙ КОД С ИСПРАВЛЕНИЯМИ
// Цель: .NET 8.0, Platform target = x64
// Требуются ссылки на AcDbMgd.dll, AcMgd.dll, AcCoreMgd.dll из установки AutoCAD 2026.

using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.Colors;
using System;
using System.Collections.Generic;
using System.Linq;
using Exception = System.Exception;

[assembly: CommandClass(typeof(ArmLinkDemo.Class1))]

namespace ArmLinkDemo
{
    // ====================================================================
    // СТРУКТУРА ДАННЫХ ДЛЯ СПЕЦИФИКАЦИИ
    // ====================================================================
    public class SpecificationRow
    {
        public string Npoz { get; set; }
        public string Atype { get; set; }
        public string Adiam { get; set; }
        public string Len { get; set; }
        public int TotalQuantity { get; set; }
        public double TotalMassKg { get; set; }
        public bool HasOverlapping { get; set; }
    }

    public class Class1 : IExtensionApplication
    {
        // ====================================================================
        // КОНСТАНТЫ И НАСТРОЙКИ
        // ====================================================================
        private const string RegAppLink = "ARM_LINK";
        private const string TargetBlockName = "arm-info";
        private const string AttrTagXY = "X,Y";
        private const string AttrTagADIAM = "ADIAM";
        private const string AttrTagSTEP = "STEP";
        private const string AttrTagAQUON = "AQUON";
        private const string AttrTagATYPE = "ATYPE";
        private const string AttrTagAFIG = "AFIG";
        private const string AttrTagNPOZ = "NPOZ";

        private const int RoundStepMm = 10;
        private const int MaxRebarLengthMm = 11700;
        private const double OverlapFactor = 34.0;

        // Маппинг цвета полилинии (ACI) -> диаметр (мм)
        private static readonly Dictionary<int, int> PolylineColorToDia = new Dictionary<int, int>
        {
            { 1, 8 },
            { 4, 12 },
            { 3, 16 }
        };

        // Маппинг цвета размера (ACI) -> шаг (мм)
        private static readonly Dictionary<int, int> DimColorToStep = new Dictionary<int, int>
        {
            { 2, 150 },
            { 1, 250 },
            { 5, 300 }
        };

        // Маппинг для ATYPE: код -> отображаемый текст
        // Ключи - латиница, для соответствия атрибутам. Значения - кириллица, для отображения в диалоге.
        private static readonly Dictionary<string, string> ATypeMap = new Dictionary<string, string>
        {
            {"A500С", "А500С"},
            {"A400", "А400"},
            {"A240", "А240"}
        };
        // Маппинг для AFIG: код -> отображаемый текст
        private static readonly Dictionary<string, string> AFigMap = new Dictionary<string, string>
        {
            {"1", "Прямая"},
            {"9", "Прочие"}
        };

        // Маппинг ATYPE -> Стандарт (ГОСТ)
        // Ключи - латиница, для соответствия атрибутам блоков
        private static readonly Dictionary<string, string> StandardMap = new Dictionary<string, string>
        {
            {"A240", "ГОСТ Р 52544-2006"},
            {"A300", "ГОСТ Р 52544-2006"},
            {"A400", "ГОСТ Р 52544-2006"},
            {"A500", "ГОСТ Р 52544-2006"},
            {"A500С", "ГОСТ Р 52544-2006"},
            {"B500", "ГОСТ 10884-94"}
        };

        // Маппинг Диаметра -> Линейный вес (кг/м)
        private static readonly Dictionary<int, double> LinearWeightMap = new Dictionary<int, double>
        {
            { 8, 0.395 },
            { 12, 0.888 },
            { 16, 1.578 },
            { 20, 2.467 } // Добавлен диаметр 20
        };

        private static bool _inInternalChange = false;

        // ====================================================================
        // МЕТОДЫ IExtensionApplication
        // ====================================================================
        public void Initialize()
        {
            Application.DocumentManager.DocumentActivated -= OnDocumentActivated;
            Application.DocumentManager.DocumentActivated += OnDocumentActivated;

            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc != null)
            {
                AttachToEvents(doc.Database);
            }
        }

        public void Terminate()
        {
            Application.DocumentManager.DocumentActivated -= OnDocumentActivated;

            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc != null)
            {
                DetachFromEvents(doc.Database);
            }
        }

        private void OnDocumentActivated(object sender, DocumentCollectionEventArgs e)
        {
            var oldDoc = e.Document.Database;
            DetachFromEvents(oldDoc);

            var newDoc = Application.DocumentManager.MdiActiveDocument;
            if (newDoc != null)
            {
                AttachToEvents(newDoc.Database);
            }
        }

        private void AttachToEvents(Database db)
        {
            if (db == null) return;
            db.ObjectModified -= OnObjectModified;
            db.ObjectErased -= OnObjectErased;
            db.ObjectModified += OnObjectModified;
            db.ObjectErased += OnObjectErased;
        }

        private void DetachFromEvents(Database db)
        {
            if (db == null) return;
            db.ObjectModified -= OnObjectModified;
            db.ObjectErased -= OnObjectErased;
        }

        // ====================================================================
        // КОМАНДА LINKBLOCK 
        // ====================================================================
        [CommandMethod("LINKBLOCK")]
        public void LinkBlock()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var db = doc.Database;
            var ed = doc.Editor;

            try
            {
                var plSel = ed.GetEntity("\nВыберите полилинию: ");
                if (plSel.Status != PromptStatus.OK) return;

                var dimSel = ed.GetEntity("\nВыберите линейный размер: ");
                if (dimSel.Status != PromptStatus.OK) return;

                var brSel = ed.GetEntity("\nВыберите блок для связи: ");
                if (brSel.Status != PromptStatus.OK) return;

                var atypePrompt = new PromptKeywordOptions("\nВыберите класс арматуры:");
                foreach (var kvp in ATypeMap)
                {
                    atypePrompt.Keywords.Add(kvp.Key, kvp.Value, kvp.Value);
                }
                atypePrompt.Keywords.Default = ATypeMap.Keys.First();
                var atypeResult = ed.GetKeywords(atypePrompt);
                if (atypeResult.Status != PromptStatus.OK) return;
                var selectedAtype = atypeResult.StringResult;

                var afigPrompt = new PromptKeywordOptions("\nВыберите форму арматуры:");
                foreach (var kvp in AFigMap)
                {
                    afigPrompt.Keywords.Add(kvp.Key, kvp.Value, kvp.Value);
                }
                afigPrompt.Keywords.Default = AFigMap.Keys.First();
                var afigResult = ed.GetKeywords(afigPrompt);
                if (afigResult.Status != PromptStatus.OK) return;
                var selectedAfig = afigResult.StringResult;

                using (var dl = doc.LockDocument())
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var plEnt = tr.GetObject(plSel.ObjectId, OpenMode.ForWrite) as Entity;
                    var dimEnt = tr.GetObject(dimSel.ObjectId, OpenMode.ForWrite) as Dimension;
                    var br = tr.GetObject(brSel.ObjectId, OpenMode.ForWrite) as BlockReference;

                    if (plEnt == null || !(plEnt is Polyline || plEnt is Polyline2d || plEnt is Polyline3d || plEnt is Curve))
                    {
                        ed.WriteMessage("\nВыбранный объект не является поддерживаемой полилинией.");
                        return;
                    }
                    if (dimEnt == null)
                    {
                        ed.WriteMessage("\nВыбранный объект не является размером.");
                        return;
                    }
                    if (br == null || !string.Equals(GetBlockName(br, tr), TargetBlockName, StringComparison.OrdinalIgnoreCase))
                    {
                        ed.WriteMessage($"\nВыбранный объект не является блоком '{TargetBlockName}'.");
                        return;
                    }

                    _inInternalChange = true;
                    try
                    {
                        EnsureRegApp(RegAppLink, db, tr);
                        SetXDataLink(plEnt, br, RegAppLink);
                        SetXDataLink(dimEnt, br, RegAppLink);

                        UpdateFromPolylineEntity(plEnt, db);
                        UpdateFromDimensionEntity(dimEnt, db);

                        SetBlockAttribute(br, AttrTagATYPE, selectedAtype, tr);
                        SetBlockAttribute(br, AttrTagAFIG, selectedAfig, tr);
                        SetBlockAttribute(br, AttrTagNPOZ, "?", tr);

                        tr.Commit();
                    }
                    finally
                    {
                        _inInternalChange = false;
                    }
                }
                ed.WriteMessage("\nСвязь создана. Реакторы активны.");
            }
            catch (Exception ex)
            {
                ed.WriteMessage($"\n[LINKBLOCK] Ошибка: {ex.Message}");
            }
        }

        // ====================================================================
        // КОМАНДА RENUM_ARMINFO: Перенумерация блоков арматуры
        // ====================================================================
        [CommandMethod("RENUM_ARMINFO")]
        public void RenumArmInfo()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var db = doc.Database;
            var ed = doc.Editor;

            try
            {
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var blockRefs = new List<BlockReference>();
                    var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    var btr = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

                    foreach (ObjectId objId in btr)
                    {
                        if (objId.IsValid && objId.ObjectClass.Name == "AcDbBlockReference")
                        {
                            var br = tr.GetObject(objId, OpenMode.ForRead) as BlockReference;
                            if (br != null && string.Equals(GetBlockName(br, tr), TargetBlockName, StringComparison.OrdinalIgnoreCase))
                            {
                                blockRefs.Add(br);
                            }
                        }
                    }

                    if (blockRefs.Count == 0)
                    {
                        ed.WriteMessage("\nБлоки 'arm-info' не найдены.");
                        return;
                    }

                    // 1. Сортируем все блоки по координатам
                    var orderedBlocks = blockRefs
                        .OrderByDescending(br => br.Position.Y)
                        .ThenBy(br => br.Position.X)
                        .ToList();

                    // 2. Создаем словарь для хранения соответствия "характеристики -> номер позиции"
                    var npozMap = new Dictionary<string, int>();
                    int npozCounter = 1;

                    _inInternalChange = true;
                    foreach (var br in orderedBlocks)
                    {
                        // 3. Получаем уникальные характеристики блока
                        var key = GetUniqueKey(br, tr);

                        // 4. Присваиваем номер позиции
                        if (!npozMap.TryGetValue(key, out int npoz))
                        {
                            npoz = npozCounter++;
                            npozMap.Add(key, npoz);
                        }

                        br.UpgradeOpen();
                        SetBlockAttribute(br, AttrTagNPOZ, npoz.ToString(), tr);
                        br.DowngradeOpen();
                    }

                    tr.Commit();
                    ed.WriteMessage($"\nПеренумерация завершена. Обновлено {orderedBlocks.Count} блоков. Присвоено {npozMap.Count} уникальных номеров.");
                }
            }
            catch (Exception ex)
            {
                ed.WriteMessage($"\n[RENUM_ARMINFO] Ошибка: {ex.Message}");
            }
            finally
            {
                _inInternalChange = false;
            }
        }

        // ====================================================================
        // КОМАНДА GENERATE_SPEC: Генерация спецификации
        // ====================================================================
        [CommandMethod("GENERATE_SPEC")]
        public void GenerateSpec()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var db = doc.Database;
            var ed = doc.Editor;

            var ppo = new PromptPointOptions("\nУкажите точку вставки для таблицы: ");
            var ppr = ed.GetPoint(ppo);
            if (ppr.Status != PromptStatus.OK) return;
            var insertionPoint = ppr.Value;

            try
            {
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    // 1. Сбор и агрегация данных
                    var aggregatedData = CollectAndAggregateData(db, tr);
                    if (aggregatedData.Count == 0)
                    {
                        ed.WriteMessage("\nНе найдены блоки 'arm-info' для создания спецификации.");
                        return;
                    }

                    // 2. Создание таблицы
                    bool hasOverlapping = CreateSpecTable(db, tr, insertionPoint, aggregatedData, out Table table);

                    // 3. Добавление примечания, если нужно
                    if (hasOverlapping)
                    {
                        AddOverlapNote(db, tr, insertionPoint, table);
                    }

                    tr.Commit();
                    ed.WriteMessage("\nСпецификация успешно сгенерирована.");
                }
            }
            catch (Exception ex)
            {
                ed.WriteMessage($"\n[GENERATE_SPEC] Ошибка: {ex.Message}");
            }
        }

        // ====================================================================
        // ВСПОМОГАТЕЛЬНЫЕ МЕТОДЫ ДЛЯ GENERATE_SPEC
        // ====================================================================
        private List<SpecificationRow> CollectAndAggregateData(Database db, Transaction tr)
        {
            var blockRefs = new List<BlockReference>();
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            var btr = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

            foreach (ObjectId objId in btr)
            {
                if (objId.IsValid && objId.ObjectClass.Name == "AcDbBlockReference")
                {
                    var br = tr.GetObject(objId, OpenMode.ForRead) as BlockReference;
                    if (br != null && string.Equals(GetBlockName(br, tr), TargetBlockName, StringComparison.OrdinalIgnoreCase))
                    {
                        blockRefs.Add(br);
                    }
                }
            }

            // Группируем по уникальным характеристикам
            var groups = blockRefs
                .GroupBy(br => new
                {
                    Npoz = GetAttributeValue(br, AttrTagNPOZ, tr),
                    AType = GetAttributeValue(br, AttrTagATYPE, tr),
                    ADiam = GetAttributeValue(br, AttrTagADIAM, tr),
                    Len = GetAttributeValue(br, AttrTagXY, tr)
                })
                .ToList();

            var result = new List<SpecificationRow>();
            foreach (var group in groups)
            {
                var row = new SpecificationRow
                {
                    Npoz = group.Key.Npoz,
                    Atype = group.Key.AType,
                    Adiam = group.Key.ADiam,
                    Len = group.Key.Len,
                    TotalQuantity = 0,
                    HasOverlapping = false
                };

                // Суммируем количество
                foreach (var br in group)
                {
                    if (int.TryParse(GetAttributeValue(br, AttrTagAQUON, tr), out int quantity))
                    {
                        row.TotalQuantity += quantity;
                    }
                }

                // Считаем массу
                double totalLengthForMass = 0.0;
                int diameter = 0;
                string diamStr = group.Key.ADiam?.Trim(' ', '%', 'c');
                if (int.TryParse(diamStr, out diameter) && LinearWeightMap.ContainsKey(diameter))
                {
                    if (double.TryParse(group.Key.Len, out double lenMm))
                    {
                        // Учитываем перехлёст
                        if (lenMm > MaxRebarLengthMm)
                        {
                            row.HasOverlapping = true;
                            double overlapLength = CalculateOverlapLength(lenMm, diameter);
                            totalLengthForMass = (lenMm + overlapLength) * row.TotalQuantity;
                        }
                        else
                        {
                            totalLengthForMass = lenMm * row.TotalQuantity;
                        }
                    }
                    // Расчет массы
                    double linearWeight = LinearWeightMap[diameter];
                    row.TotalMassKg = (totalLengthForMass / 1000.0) * linearWeight;
                }
                else
                {
                    // Если не удалось получить диаметр или линейный вес
                    row.TotalMassKg = 0.0;
                }
                result.Add(row);
            }

            // Сортировка по Npoz как числам
            result = result.OrderBy(r => int.TryParse(r.Npoz, out int n) ? n : int.MaxValue).ToList();

            return result;
        }

        private bool CreateSpecTable(Database db, Transaction tr, Point3d insertionPoint, List<SpecificationRow> data, out Table table)
        {
            table = new Table();
            table.SetDatabaseDefaults();
            table.TableStyle = db.Tablestyle;

            double dimScale = Convert.ToDouble(Application.GetSystemVariable("DIMSCALE"));

            int rowCount = data.Count + 7; // +1 заголовок, +2 раздела, +data, +1 пустая, +1 материалы, +1 бетон
            int colCount = 5;
            table.SetSize(rowCount, colCount);

            // Параметры таблицы, масштабируемые с DIMSCALE
            table.SetRowHeight(6 * dimScale); // Единая высота для всех строк
            table.SetColumnWidth(0, 15 * dimScale);
            table.SetColumnWidth(1, 60 * dimScale);
            table.SetColumnWidth(2, 75 * dimScale);
            table.SetColumnWidth(3, 15 * dimScale);
            table.SetColumnWidth(4, 20 * dimScale);

            table.Position = insertionPoint;

            // Стиль текста
            var ts = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
            var styleId = ts.Has("Arial") ? ts["Arial"] : db.Textstyle;
            table.Cells.TextHeight = 2.5 * dimScale;
            table.Cells.TextStyleId = styleId;
            table.Cells.Alignment = CellAlignment.MiddleCenter;

            // Заголовок спецификации
            table.MergeCells(CellRange.Create(table, 0, 0, 0, colCount - 1));
            table.Cells[0, 0].TextString = "Спецификация арматуры на лист";
            table.Cells[0, 0].Alignment = CellAlignment.MiddleCenter;
            table.Cells[0, 0].TextHeight = 4 * dimScale;

            // Заголовки колонок
            table.SetRowHeight(1, 15 * dimScale);
            table.Cells[1, 0].TextString = "Марка поз.";
            table.Cells[1, 1].TextString = "Обозначение";
            table.Cells[1, 2].TextString = "Наименование";
            table.Cells[1, 3].TextString = "Кол-во";
            table.Cells[1, 4].TextString = "Примечание";

            // Разделы
            table.Cells[2, 0].TextString = "Сборочные единицы";
            table.MergeCells(CellRange.Create(table, 2, 0, 2, colCount - 1));
            table.Cells[3, 0].TextString = "Арматурные стержни";
            table.MergeCells(CellRange.Create(table, 3, 0, 3, colCount - 1));

            bool hasOverlapping = false;

            // Заполнение данными
            for (int i = 0; i < data.Count; i++)
            {
                var rowData = data[i];
                int rowIndex = i + 4;

                table.Cells[rowIndex, 0].TextString = rowData.Npoz;

                string standard = StandardMap.ContainsKey(rowData.Atype) ? StandardMap[rowData.Atype] : "?";
                table.Cells[rowIndex, 1].TextString = standard;

                string lenSuffix = rowData.HasOverlapping ? "*" : "";
                // Используем ATypeMap для отображения кириллицы
                string displayAtype = ATypeMap.ContainsKey(rowData.Atype) ? ATypeMap[rowData.Atype] : rowData.Atype;
                table.Cells[rowIndex, 2].TextString = $"{rowData.Adiam} {displayAtype} L={rowData.Len}{lenSuffix}";

                table.Cells[rowIndex, 3].TextString = rowData.TotalQuantity.ToString();

                table.Cells[rowIndex, 4].TextString = rowData.TotalMassKg.ToString("F2");

                if (rowData.HasOverlapping) hasOverlapping = true;
            }

            // Индексы для новых строк
            int emptyRowIndex = data.Count + 4;
            int materialsRowIndex = data.Count + 5;
            int betonRowIndex = data.Count + 6;

            // Пустая строка-разделитель (уже создана, просто не заполняем)
            // Строка с разделом "Материалы"
            table.Cells[materialsRowIndex, 2].TextString = "Материалы";

            // Строка с бетоном
            table.Cells[betonRowIndex, 2].TextString = "Бетон класса В25";

            var btr = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
            btr.AppendEntity(table);
            tr.AddNewlyCreatedDBObject(table, true);

            return hasOverlapping;
        }

        private void AddOverlapNote(Database db, Transaction tr, Point3d insertionPoint, Table table)
        {
            var mtext = new MText();
            mtext.SetDatabaseDefaults();
            double dimScale = Convert.ToDouble(Application.GetSystemVariable("DIMSCALE"));

            // Расстояние от таблицы
            // Получаем высоту таблицы из ее свойств
            double tableHeight = table.Height;
            mtext.Location = insertionPoint - new Vector3d(0, (tableHeight + 10 * dimScale), 0);

            mtext.Contents = $"* - расход арматуры учтен с учетом стыков с перехлестом {OverlapFactor} диаметра";
            mtext.TextHeight = 2.5 * dimScale;

            var ts = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
            if (ts.Has("Arial"))
            {
                mtext.TextStyleId = ts["Arial"];
            }

            var btr = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
            btr.AppendEntity(mtext);
            tr.AddNewlyCreatedDBObject(mtext, true);
        }

        private double CalculateOverlapLength(double lengthMm, int diameterMm)
        {
            // Определение количества стыков
            int numberOfSplices = (int)Math.Floor(lengthMm / MaxRebarLengthMm);
            if (numberOfSplices < 1) return 0.0;

            double extraLength = numberOfSplices * OverlapFactor * diameterMm;

            // Округление до 10 мм вверх
            return Math.Ceiling(extraLength / 10.0) * 10.0;
        }

        // ====================================================================
        // РЕАКТОРЫ: Автоматическое обновление
        // ====================================================================
        private void OnObjectModified(object sender, ObjectEventArgs e)
        {
            if (_inInternalChange || e.DBObject == null) return;

            var dbo = e.DBObject;
            var db = dbo.Database;

            _inInternalChange = true;
            try
            {
                if (dbo is Polyline || dbo is Polyline2d || dbo is Polyline3d || dbo is Curve)
                {
                    UpdateFromPolylineEntity(dbo, db);
                }

                if (dbo is Dimension dim)
                {
                    UpdateFromDimensionEntity(dim, db);
                }
            }
            catch (Exception ex)
            {
                try { Application.DocumentManager.MdiActiveDocument?.Editor.WriteMessage($"\n[Reactor] Ошибка: {ex.Message}"); }
                catch { }
            }
            finally
            {
                _inInternalChange = false;
            }
        }

        private void OnObjectErased(object sender, ObjectErasedEventArgs e)
        {
            if (_inInternalChange || e.DBObject == null) return;
            if (!e.Erased) return;

            var dbo = e.DBObject;
            var db = dbo.Database;

            _inInternalChange = true;
            try
            {
                string handleHex = TryGetLinkedBlockHandleFromXData(dbo, RegAppLink);
                if (string.IsNullOrEmpty(handleHex)) return;

                using (var tr = db.TransactionManager.StartTransaction())
                {
                    if (TryGetObjectIdByHandle(db, handleHex, out ObjectId brId) && brId.IsValid)
                    {
                        var br = tr.GetObject(brId, OpenMode.ForWrite, false, true) as BlockReference;
                        if (br != null)
                        {
                            SetBlockAttribute(br, AttrTagXY, "?", tr);
                            SetBlockAttribute(br, AttrTagADIAM, "?", tr);
                            SetBlockAttribute(br, AttrTagSTEP, "?", tr);
                            SetBlockAttribute(br, AttrTagAQUON, "?", tr);

                            Application.DocumentManager.MdiActiveDocument?.Editor.WriteMessage(
                                $"\n[Reactor] Связь для блока '{br.ObjectId.Handle.ToString()}' потеряна: исходный объект удален."
                            );
                        }
                    }
                    tr.Commit();
                }
            }
            catch (Exception ex)
            {
                try { Application.DocumentManager.MdiActiveDocument?.Editor.WriteMessage($"\n[ErasedReactor] Ошибка: {ex.Message}"); }
                catch { }
            }
            finally
            {
                _inInternalChange = false;
            }
        }

        // ====================================================================
        // МЕТОДЫ ОБНОВЛЕНИЯ АТРИБУТОВ БЛОКА
        // ====================================================================
        private void UpdateFromPolylineEntity(DBObject plObj, Database db)
        {
            string handleHex = TryGetLinkedBlockHandleFromXData(plObj, RegAppLink);
            if (string.IsNullOrEmpty(handleHex)) return;

            using (var tr = db.TransactionManager.StartTransaction())
            {
                if (!TryGetObjectIdByHandle(db, handleHex, out ObjectId brId) || !brId.IsValid || brId.IsErased)
                    return;

                var br = tr.GetObject(brId, OpenMode.ForWrite, false, true) as BlockReference;
                if (br == null) return;

                double rawLen = GetEntityCurveLength(plObj as Entity);
                double rounded = Math.Round(rawLen / RoundStepMm) * RoundStepMm;
                SetBlockAttribute(br, AttrTagXY, ((int)Math.Round(rounded)).ToString(), tr);

                int aci = GetEntityColorIndex(plObj as Entity);
                if (PolylineColorToDia.TryGetValue(aci, out int dia))
                {
                    SetBlockAttribute(br, AttrTagADIAM, $"%%c{dia}", tr);
                }
                else
                {
                    SetBlockAttribute(br, AttrTagADIAM, "?", tr);
                }

                tr.Commit();
            }
        }

        private void UpdateFromDimensionEntity(Dimension dim, Database db)
        {
            string handleHex = TryGetLinkedBlockHandleFromXData(dim, RegAppLink);
            if (string.IsNullOrEmpty(handleHex)) return;

            using (var tr = db.TransactionManager.StartTransaction())
            {
                if (!TryGetObjectIdByHandle(db, handleHex, out ObjectId brId) || !brId.IsValid || brId.IsErased)
                    return;

                var br = tr.GetObject(brId, OpenMode.ForWrite, false, true) as BlockReference;
                if (br == null) return;

                int step = 0;
                int aci = GetEntityColorIndex(dim);
                if (DimColorToStep.TryGetValue(aci, out int mappedStep))
                    step = mappedStep;

                if (step > 0)
                {
                    SetBlockAttribute(br, AttrTagSTEP, $"Ш. {step}", tr);
                }
                else
                {
                    SetBlockAttribute(br, AttrTagSTEP, "?", tr);
                }

                double len = GetLinearDimensionLength(dim);

                if (step > 0)
                {
                    int aquon = (int)Math.Ceiling(len / step) + 1;
                    SetBlockAttribute(br, AttrTagAQUON, aquon.ToString(), tr);
                }
                else
                {
                    SetBlockAttribute(br, AttrTagAQUON, "?", tr);
                }

                tr.Commit();
            }
        }

        // ====================================================================
        // ВСПОМОГАТЕЛЬНЫЕ МЕТОДЫ
        // ====================================================================
        private static string GetBlockName(BlockReference br, Transaction tr)
        {
            try
            {
                var btr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                return btr?.Name ?? "";
            }
            catch
            {
                return "";
            }
        }

        private static void EnsureRegApp(string name, Database db, Transaction tr)
        {
            var rt = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (!rt.Has(name))
            {
                rt.UpgradeOpen();
                var rec = new RegAppTableRecord { Name = name };
                rt.Add(rec);
                tr.AddNewlyCreatedDBObject(rec, true);
                rt.DowngradeOpen();
            }
        }

        private static void SetXDataLink(DBObject carrier, BlockReference targetBlock, string regAppName)
        {
            if (carrier == null || targetBlock == null) return;

            using (var rb = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, regAppName),
                new TypedValue((int)DxfCode.ExtendedDataHandle, targetBlock.ObjectId.Handle)))
            {
                carrier.XData = rb;
            }
        }

        private static string TryGetLinkedBlockHandleFromXData(DBObject obj, string regAppName)
        {
            var rb = obj.XData;
            if (rb == null) return null;
            var arr = rb.AsArray();

            bool ourSection = false;
            foreach (var tv in arr)
            {
                if (tv.TypeCode == (int)DxfCode.ExtendedDataRegAppName)
                {
                    ourSection = string.Equals(tv.Value?.ToString(), regAppName, StringComparison.Ordinal);
                    continue;
                }
                if (ourSection && tv.TypeCode == (int)DxfCode.ExtendedDataHandle)
                {
                    return tv.Value?.ToString();
                }
            }
            return null;
        }

        private static bool TryGetObjectIdByHandle(Database db, string handleHex, out ObjectId id)
        {
            id = ObjectId.Null;
            try
            {
                var h = new Handle(Convert.ToInt64(handleHex, 16));
                id = db.GetObjectId(false, h, 0);
                return id.IsValid;
            }
            catch
            {
                id = ObjectId.Null;
                return false;
            }
        }

        private static double GetEntityCurveLength(Entity ent)
        {
            if (ent is Curve cv)
            {
                try
                {
                    return cv.GetDistanceAtParameter(cv.EndParam) - cv.GetDistanceAtParameter(cv.StartParam);
                }
                catch { }
            }
            return 0.0;
        }

        private static double GetLinearDimensionLength(Dimension dim)
        {
            if (dim == null) return 0.0;

            double len = 0.0;
            try { len = dim.Measurement; } catch { }

            if (len > 0) return len;

            if (dim is AlignedDimension ad)
            {
                return ad.XLine1Point.DistanceTo(ad.XLine2Point);
            }
            if (dim is RotatedDimension rd)
            {
                return rd.XLine1Point.DistanceTo(rd.XLine2Point);
            }

            return 0.0;
        }

        private static int GetEntityColorIndex(Entity ent)
        {
            try
            {
                if (ent.Color.ColorIndex == 256)
                {
                    using (var tr = ent.Database.TransactionManager.StartTransaction())
                    {
                        var layer = tr.GetObject(ent.LayerId, OpenMode.ForRead) as LayerTableRecord;
                        return layer?.Color?.ColorIndex ?? 256;
                    }
                }
                return ent?.Color?.ColorIndex ?? 256;
            }
            catch
            {
                return 256;
            }
        }

        // Вспомогательный метод для получения значения атрибута
        private static string GetAttributeValue(BlockReference br, string tag, Transaction tr)
        {
            if (br?.AttributeCollection == null) return null;

            foreach (ObjectId attId in br.AttributeCollection)
            {
                var ar = tr.GetObject(attId, OpenMode.ForRead, false, true) as AttributeReference;
                if (ar != null && string.Equals(ar.Tag, tag, StringComparison.OrdinalIgnoreCase))
                {
                    return ar.TextString;
                }
            }
            return null;
        }

        // Вспомогательный метод для создания уникального ключа на основе атрибутов
        private static string GetUniqueKey(BlockReference br, Transaction tr)
        {
            var atype = GetAttributeValue(br, AttrTagATYPE, tr) ?? "";
            var afig = GetAttributeValue(br, AttrTagAFIG, tr) ?? "";
            var adiam = GetAttributeValue(br, AttrTagADIAM, tr) ?? "";
            var len = GetAttributeValue(br, AttrTagXY, tr) ?? "";
            return $"{afig}_{atype}_{adiam}_{len}";
        }

        private static void SetBlockAttribute(BlockReference br, string tag, string value, Transaction tr)
        {
            if (br?.AttributeCollection == null) return;

            foreach (ObjectId attId in br.AttributeCollection)
            {
                var ar = tr.GetObject(attId, OpenMode.ForWrite, false, true) as AttributeReference;
                if (ar == null || string.Equals(ar.Tag, tag, StringComparison.OrdinalIgnoreCase) == false) continue;

                ar.TextString = value;
                try
                {
                    ar.AdjustAlignment(br.Database);
                }
                catch { }
                break;
            }
        }
    }
}