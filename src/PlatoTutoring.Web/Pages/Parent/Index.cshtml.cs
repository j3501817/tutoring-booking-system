using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PlatoTutoring.Web.Data;
using PlatoTutoring.Web.Models;
using PlatoTutoring.Web.Services;

namespace PlatoTutoring.Web.Pages.Parent;

public class CalendarDaySummary
{
    public DateOnly Date { get; set; }
    public int SmallGroupCount { get; set; }
    public int GroupCount { get; set; }
    public List<TutoringSlot> Slots { get; set; } = new();
    public int TotalSlots => SmallGroupCount + GroupCount;
    public int TotalRemainingSeats { get; set; }
    public bool HasMyBooking { get; set; }
    public bool IsFull => TotalRemainingSeats <= 0 && TotalSlots > 0;
}

public record RecurringCreditCheckResult(
    bool IsSufficient,
    int RequiredCredits,
    int SmallGroupCount,
    int GroupCounselingCount,
    int Shortfall);

public static class RecurringBookingHelper
{
    /// <summary>
    /// 取得該日期所屬週的週一日期（週一～週日視為同一週）。
    /// </summary>
    public static DateOnly GetWeekMonday(DateOnly date)
    {
        var daysSinceMonday = ((int)date.DayOfWeek + 6) % 7;
        return date.AddDays(-daysSinceMonday);
    }

    /// <summary>
    /// 針對開放時段日期清單（已排除休假日）計算隔週（每 2 週一次）應保留的週一鍵值集合。
    /// - skipHolidayWeeks = true：以實際開放週次隔週排課（遇停課週自動跳過並順延至下一開放週）。
    /// - skipHolidayWeeks = false：以日曆週數維持原單／雙週節奏（遇停課週直接略過不順延）。
    /// </summary>
    public static HashSet<DateOnly> SelectBiWeeklyMondays(IEnumerable<DateOnly> openSlotDates, bool skipHolidayWeeks)
    {
        var orderedMondays = openSlotDates
            .Select(GetWeekMonday)
            .Distinct()
            .OrderBy(d => d)
            .ToList();

        var selected = new HashSet<DateOnly>();
        if (orderedMondays.Count == 0)
            return selected;

        if (skipHolidayWeeks)
        {
            for (int i = 0; i < orderedMondays.Count; i += 2)
            {
                selected.Add(orderedMondays[i]);
            }
        }
        else
        {
            var firstMonday = orderedMondays[0];
            foreach (var monday in orderedMondays)
            {
                var weekOffset = (monday.DayNumber - firstMonday.DayNumber) / 7;
                if (weekOffset % 2 == 0)
                {
                    selected.Add(monday);
                }
            }
        }

        return selected;
    }

    /// <summary>
    /// 計算批次預約所需堂數並檢核學生可用堂數是否足夠（小組指導 1 堂／次，團體輔導免扣堂）。
    /// </summary>
    public static RecurringCreditCheckResult EvaluateCredits(int studentTotalCredits, IEnumerable<SlotType> slotTypes)
    {
        var smallGroupCount = 0;
        var groupCounselingCount = 0;

        foreach (var t in slotTypes)
        {
            if (t == SlotType.SmallGroup)
                smallGroupCount++;
            else
                groupCounselingCount++;
        }

        var requiredCredits = smallGroupCount;
        var shortfall = Math.Max(0, requiredCredits - studentTotalCredits);
        return new RecurringCreditCheckResult(
            IsSufficient: shortfall == 0,
            RequiredCredits: requiredCredits,
            SmallGroupCount: smallGroupCount,
            GroupCounselingCount: groupCounselingCount,
            Shortfall: shortfall);
    }
}

[Authorize(Policy = "ParentAccess")]
public class IndexModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly CreditLedgerService _ledgerService;
    private readonly BookingService _bookingService;

    public IndexModel(AppDbContext db, CreditLedgerService ledgerService, BookingService bookingService)
    {
        _db = db;
        _ledgerService = ledgerService;
        _bookingService = bookingService;
    }

    public AppUser CurrentUser { get; set; } = null!;
    public List<Student> AuthorizedStudents { get; set; } = new();
    public Student? SelectedStudent { get; set; }
    public CourseProgress? CurrentProgress { get; set; }
    public List<AttendancePurposeOption> PurposeOptions { get; set; } = new();
    public List<FieldOption> GradeOptions { get; set; } = new();
    public List<TutoringSlot> AvailableSlots { get; set; } = new();
    public List<TutoringSlot> AllCurrentSlots { get; set; } = new();
    public List<DateOnly> SlotDates { get; set; } = new();
    public DateOnly? SelectedDate { get; set; }
    public List<Booking> StudentBookings { get; set; } = new();
    public List<WaitlistEntry> StudentWaitlistEntries { get; set; } = new();
    public List<CreditLedgerEntry> StudentLedgerEntries { get; set; } = new();
    public List<HomeworkWatchItem> OpenHomeworkItems { get; set; } = new();
    public List<LineNotificationLog> RecentLineLogs { get; set; } = new();
    public HashSet<DateOnly> HolidayDates { get; set; } = new();
    public Dictionary<DateOnly, string> HolidayNames { get; set; } = new();

    public DateOnly TodayDate { get; set; }
    public DateOnly CurrentStartDate { get; set; }
    public DateOnly CurrentEndDate { get; set; }
    public DateOnly? PrevWeekStartDate { get; set; }
    public DateOnly NextWeekStartDate { get; set; }
    public bool CanGoPrevWeek => PrevWeekStartDate.HasValue;
    public bool IsCurrentWeek => CurrentStartDate == TodayDate;
    public List<DateOnly> SevenDays { get; set; } = new();
    public Dictionary<DateOnly, CalendarDaySummary> CalendarDaysSummary { get; set; } = new();
    public int CalendarYear { get; set; }
    public int CalendarMonth { get; set; }
    public int PrevYear { get; set; }
    public int PrevMonth { get; set; }
    public int NextYear { get; set; }
    public int NextMonth { get; set; }
    public int StartDayOfWeek { get; set; }
    public int DaysInMonth { get; set; }

    public async Task<IActionResult> OnGetAsync(int? studentId, string? date, int? year = null, int? month = null, string? startDate = null)
    {
        await DbInitializer.EnsureInitializedSafeAsync(_db, _ledgerService, _bookingService);
        await _bookingService.SyncCurrentProgressesByDateAsync();
        await _bookingService.ProcessExpiredWaitlistHoldsAsync();

        var user = await GetCurrentParentOrAdminAsync();
        if (user == null)
            return RedirectToPage("/Account/Login");

        CurrentUser = user;

        var holidays = await _db.AcademicHolidays
            .Where(h => h.IsActive)
            .ToListAsync();
        HolidayDates = holidays.Select(h => h.Date).ToHashSet();
        HolidayNames = holidays.ToDictionary(h => h.Date, h => h.Name);

        GradeOptions = await _db.FieldOptions
            .Where(f => f.Category == FieldCategories.Grade && f.IsActive)
            .OrderBy(f => f.SortOrder)
            .ToListAsync();

        if (user.Role == UserRole.Admin || user.Role == UserRole.Teacher)
        {
            AuthorizedStudents = await _db.Students
                .Where(s => !s.IsDroppedOut)
                .OrderBy(s => s.Id)
                .ToListAsync();
        }
        else
        {
            AuthorizedStudents = await _db.ParentStudentLinks
                .Where(l => l.ParentUserId == user.Id && l.Student != null)
                .Select(l => l.Student!)
                .OrderBy(s => s.Id)
                .ToListAsync();
        }

        SelectedStudent = studentId.HasValue
            ? AuthorizedStudents.FirstOrDefault(s => s.Id == studentId.Value) ?? AuthorizedStudents.FirstOrDefault()
            : AuthorizedStudents.FirstOrDefault();

        CurrentProgress = await _db.CourseProgresses
            .Include(p => p.Semester)
            .FirstOrDefaultAsync(p => p.IsCurrentProgress);

        PurposeOptions = await _db.AttendancePurposeOptions
            .Where(p => p.IsActive)
            .OrderBy(p => p.SortOrder)
            .ToListAsync();

        if (SelectedStudent != null)
        {
            // 預約清單只需要顯示今天（含今天）以後的預約清單，已取消不顯示
            var todayTaipei = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
            var todayStartUtc = DateTime.SpecifyKind(todayTaipei.ToDateTime(TimeOnly.MinValue).AddHours(-8), DateTimeKind.Utc);

            StudentBookings = await _db.Bookings
                .Include(b => b.TutoringSlot)
                .ThenInclude(s => s!.CourseProgress)
                .Include(b => b.TutoringSlot)
                .ThenInclude(s => s!.TeacherUser)
                .Where(b => b.StudentId == SelectedStudent.Id && b.Status == BookingStatus.Confirmed && b.TutoringSlot != null && b.TutoringSlot.StartsAtUtc >= todayStartUtc)
                .OrderBy(b => b.TutoringSlot!.StartsAtUtc)
                .ToListAsync();

            StudentWaitlistEntries = await _db.WaitlistEntries
                .Include(w => w.TutoringSlot)
                .ThenInclude(s => s!.CourseProgress)
                .Where(w => w.StudentId == SelectedStudent.Id)
                .OrderByDescending(w => w.CreatedAtUtc)
                .ToListAsync();

            StudentLedgerEntries = await _db.CreditLedgerEntries
                .Where(e => e.StudentId == SelectedStudent.Id)
                .OrderByDescending(e => e.CreatedAtUtc)
                .ThenByDescending(e => e.Id)
                .ToListAsync();

            OpenHomeworkItems = await _db.HomeworkWatchItems
                .Include(h => h.CourseProgress)
                .Where(h => h.StudentId == SelectedStudent.Id && !h.IsResolvedByBooking)
                .OrderByDescending(h => h.FirstNotifiedAtUtc)
                .ToListAsync();
        }

        var nowTpe = BookingService.ToTaipeiTime(DateTime.UtcNow);
        TodayDate = DateOnly.FromDateTime(nowTpe);

        var rawCurrentSlots = await _db.TutoringSlots
            .Include(s => s.TeacherUser)
            .Include(s => s.CourseProgress)
            .Where(s => s.CourseProgress != null && s.CourseProgress.IsCurrentProgress)
            .OrderBy(s => s.StartsAtUtc)
            .ToListAsync();

        // 嚴格過濾：今天之前的過期課堂不再顯示
        var allCurrentSlots = rawCurrentSlots
            .Where(s => DateOnly.FromDateTime(BookingService.ToTaipeiTime(s.StartsAtUtc)) >= TodayDate)
            .ToList();

        AllCurrentSlots = allCurrentSlots;

        SlotDates = allCurrentSlots
            .Select(s => DateOnly.FromDateTime(BookingService.ToTaipeiTime(s.StartsAtUtc)))
            .Distinct()
            .OrderBy(d => d)
            .ToList();

        // 起始日判定：往前只到今天為止，往後暫時不限
        if (!string.IsNullOrWhiteSpace(startDate) && DateOnly.TryParse(startDate, out var parsedStart))
        {
            CurrentStartDate = parsedStart < TodayDate ? TodayDate : parsedStart;
        }
        else
        {
            CurrentStartDate = TodayDate;
        }

        SevenDays = Enumerable.Range(0, 7).Select(i => CurrentStartDate.AddDays(i)).ToList();
        CurrentEndDate = SevenDays.Last();

        // 往前七天計算：若當前起始日大於今天，可往前七天（最多退到今天）
        if (CurrentStartDate > TodayDate)
        {
            var targetPrev = CurrentStartDate.AddDays(-7);
            PrevWeekStartDate = targetPrev < TodayDate ? TodayDate : targetPrev;
        }
        else
        {
            PrevWeekStartDate = null;
        }

        // 往後七天計算：往後暫時不限
        NextWeekStartDate = CurrentStartDate.AddDays(7);

        if (!string.IsNullOrWhiteSpace(date) && DateOnly.TryParse(date, out var parsedDate) && parsedDate >= TodayDate)
        {
            SelectedDate = parsedDate;
            AvailableSlots = allCurrentSlots
                .Where(s => DateOnly.FromDateTime(BookingService.ToTaipeiTime(s.StartsAtUtc)) == parsedDate)
                .ToList();
        }
        else
        {
            // 僅在當前顯示的 7 天範圍內選取最近有課的一天，絕不回退選取過去或其他週的舊日期
            var upcomingInSevenDays = SevenDays.FirstOrDefault(d => SlotDates.Contains(d));
            SelectedDate = upcomingInSevenDays != default ? upcomingInSevenDays : null;

            if (SelectedDate.HasValue)
            {
                AvailableSlots = allCurrentSlots
                    .Where(s => DateOnly.FromDateTime(BookingService.ToTaipeiTime(s.StartsAtUtc)) == SelectedDate.Value)
                    .ToList();
            }
            else
            {
                AvailableSlots = new List<TutoringSlot>();
            }
        }

        // 月曆年份與月份決定
        if (year.HasValue && month.HasValue && month.Value >= 1 && month.Value <= 12)
        {
            CalendarYear = year.Value;
            CalendarMonth = month.Value;
        }
        else if (SelectedDate.HasValue)
        {
            CalendarYear = SelectedDate.Value.Year;
            CalendarMonth = SelectedDate.Value.Month;
        }
        else if (SlotDates.Any())
        {
            CalendarYear = SlotDates.First().Year;
            CalendarMonth = SlotDates.First().Month;
        }
        else
        {
            CalendarYear = nowTpe.Year;
            CalendarMonth = nowTpe.Month;
        }

        DaysInMonth = DateTime.DaysInMonth(CalendarYear, CalendarMonth);
        StartDayOfWeek = (int)new DateOnly(CalendarYear, CalendarMonth, 1).DayOfWeek;

        var curMonthDate = new DateTime(CalendarYear, CalendarMonth, 1);
        var prevMonthDate = curMonthDate.AddMonths(-1);
        var nextMonthDate = curMonthDate.AddMonths(1);
        PrevYear = prevMonthDate.Year;
        PrevMonth = prevMonthDate.Month;
        NextYear = nextMonthDate.Year;
        NextMonth = nextMonthDate.Month;

        // 計算每個日期的課堂摘要（小組數、團體數、已預約標示）
        CalendarDaysSummary = new Dictionary<DateOnly, CalendarDaySummary>();
        foreach (var slot in allCurrentSlots)
        {
            var d = DateOnly.FromDateTime(BookingService.ToTaipeiTime(slot.StartsAtUtc));
            if (!CalendarDaysSummary.TryGetValue(d, out var summary))
            {
                summary = new CalendarDaySummary { Date = d };
                CalendarDaysSummary[d] = summary;
            }

            if (slot.SlotType == SlotType.SmallGroup)
            {
                summary.SmallGroupCount++;
            }
            else
            {
                summary.GroupCount++;
            }

            summary.Slots.Add(slot);
            summary.TotalRemainingSeats += slot.RemainingSeats;

            if (SelectedStudent != null && StudentBookings.Any(b => b.TutoringSlotId == slot.Id && b.Status == BookingStatus.Confirmed))
            {
                summary.HasMyBooking = true;
            }
        }

        RecentLineLogs = await _db.LineNotificationLogs
            .Where(l => user.Role == UserRole.Admin || l.RecipientParentUserId == user.Id)
            .OrderByDescending(l => l.SentAtUtc)
            .Take(8)
            .ToListAsync();

        return Page();
    }

    public async Task<IActionResult> OnPostBookSlotAsync(int studentId, int slotId, string? purposeName)
    {
        var user = await GetCurrentParentOrAdminAsync();
        if (user == null) return RedirectToPage("/Account/Login");

        if (string.IsNullOrWhiteSpace(purposeName))
        {
            var defPurpose = await _db.AttendancePurposeOptions.FirstOrDefaultAsync(p => p.IsActive);
            purposeName = defPurpose?.Name ?? "課後輔導";
        }

        try
        {
            await _bookingService.CreateBookingAsync(slotId, studentId, user.Id, purposeName);
            TempData["SuccessMessage"] = "已完成預約！系統已自動按規則優先扣抵贈送堂數。";
        }
        catch (Exception ex)
        {
            if (ex.Message.Contains("續報") || ex.Message.Contains("退班"))
            {
                TempData["EnrollmentBlockedMessage"] = ex.Message;
            }
            else
            {
                TempData["ErrorMessage"] = ex.Message;
            }
        }

        var dateQuery = SelectedDate?.ToString("yyyy-MM-dd") ?? Request.Query["date"].ToString();
        return RedirectToPage(new { studentId, date = dateQuery });
    }

    public async Task<IActionResult> OnPostRecurringBookAsync(int studentId, List<int> slotIds, string? purposeName)
    {
        var user = await GetCurrentParentOrAdminAsync();
        if (user == null) return RedirectToPage("/Account/Login");

        if (string.IsNullOrWhiteSpace(purposeName))
        {
            var defPurpose = await _db.AttendancePurposeOptions.FirstOrDefaultAsync(p => p.IsActive);
            purposeName = defPurpose?.Name ?? "課後輔導";
        }

        var distinctSlotIds = slotIds?.Distinct().ToList() ?? new List<int>();
        if (distinctSlotIds.Count == 0)
        {
            TempData["ErrorMessage"] = "請至少勾選一個週期預約時段。";
            return RedirectToPage(new { studentId });
        }

        var student = await _db.Students.FindAsync(studentId);
        if (student == null)
        {
            TempData["ErrorMessage"] = "找不到指定學生資料。";
            return RedirectToPage(new { studentId });
        }

        var selectedSlots = await _db.TutoringSlots
            .Where(s => distinctSlotIds.Contains(s.Id))
            .OrderBy(s => s.StartsAtUtc)
            .ToListAsync();

        if (selectedSlots.Count == 0)
        {
            TempData["ErrorMessage"] = "找不到所選的預約時段，請重新整理後再試。";
            return RedirectToPage(new { studentId });
        }

        var activeHolidays = await _db.AcademicHolidays
            .Where(h => h.IsActive)
            .Select(h => h.Date)
            .ToListAsync();
        var holidaySet = activeHolidays.ToHashSet();

        var eligibleSlots = new List<TutoringSlot>();
        var skippedHolidayCount = 0;

        foreach (var slot in selectedSlots)
        {
            var slotDate = DateOnly.FromDateTime(BookingService.ToTaipeiTime(slot.StartsAtUtc));
            if (holidaySet.Contains(slotDate))
            {
                skippedHolidayCount++;
                continue;
            }
            eligibleSlots.Add(slot);
        }

        if (eligibleSlots.Count == 0)
        {
            TempData["ErrorMessage"] = "所選時段均為休假停課日，已自動跳過，未建立任何預約。";
            return RedirectToPage(new { studentId });
        }

        // 剩餘堂數預檢：避免小組指導勾選超過剩餘可用堂數，導致只預約一半
        var creditCheck = RecurringBookingHelper.EvaluateCredits(
            student.TotalCredits,
            eligibleSlots.Select(s => s.SlotType));

        if (!creditCheck.IsSufficient)
        {
            TempData["ErrorMessage"] =
                $"剩餘堂數不足，無法完成批次預約！目前可用 {student.TotalCredits} 堂（贈送 {student.BonusCredits} 堂＋付費 {student.PaidCredits} 堂），" +
                $"本次勾選之小組指導共需 {creditCheck.RequiredCredits} 堂（尚缺 {creditCheck.Shortfall} 堂；團體輔導免扣堂），請減少勾選時段或先儲值後再試。";
            return RedirectToPage(new { studentId });
        }

        var successCount = 0;
        var smallGroupSuccessCount = 0;
        var groupCounselingSuccessCount = 0;
        var failMessages = new List<string>();

        foreach (var slot in eligibleSlots)
        {
            try
            {
                await _bookingService.CreateBookingAsync(slot.Id, studentId, user.Id, purposeName);
                successCount++;
                if (slot.SlotType == SlotType.SmallGroup)
                    smallGroupSuccessCount++;
                else
                    groupCounselingSuccessCount++;
            }
            catch (Exception ex)
            {
                failMessages.Add(ex.Message);
            }
        }

        if (successCount > 0)
        {
            var latestStudent = await _db.Students.AsNoTracking().FirstOrDefaultAsync(s => s.Id == studentId);
            var remainingSummary = latestStudent != null
                ? $"，剩餘可用 {latestStudent.TotalCredits} 堂（贈送 {latestStudent.BonusCredits}＋付費 {latestStudent.PaidCredits}）"
                : string.Empty;

            var detailParts = new List<string>();
            if (smallGroupSuccessCount > 0) detailParts.Add($"小組指導 {smallGroupSuccessCount} 堂【扣 {smallGroupSuccessCount} 堂】");
            if (groupCounselingSuccessCount > 0) detailParts.Add($"團體輔導 {groupCounselingSuccessCount} 堂【免扣堂】");
            var detailText = detailParts.Count > 0 ? $"（{string.Join("、", detailParts)}）" : string.Empty;

            var extraNotes = new List<string>();
            if (skippedHolidayCount > 0) extraNotes.Add($"已自動跳過 {skippedHolidayCount} 筆休假停課時段");
            if (failMessages.Count > 0) extraNotes.Add($"其餘 {failMessages.Count} 筆失敗：{failMessages.First()}");
            var noteText = extraNotes.Count > 0 ? $"（{string.Join("；", extraNotes)}）" : string.Empty;

            TempData["SuccessMessage"] = $"已成功批次預約 {successCount} 堂課{detailText}{remainingSummary}{noteText}！";
        }
        else
        {
            var combinedError = string.Join("；", failMessages.Distinct());
            if (combinedError.Contains("續報") || combinedError.Contains("退班"))
            {
                TempData["EnrollmentBlockedMessage"] = combinedError;
            }
            else
            {
                TempData["ErrorMessage"] = $"批次預約失敗：{combinedError}";
            }
        }

        return RedirectToPage(new { studentId });
    }

    public async Task<IActionResult> OnPostJoinWaitlistAsync(int studentId, int slotId, string? purposeName)
    {
        var user = await GetCurrentParentOrAdminAsync();
        if (user == null) return RedirectToPage("/Account/Login");

        if (string.IsNullOrWhiteSpace(purposeName))
        {
            var defPurpose = await _db.AttendancePurposeOptions.FirstOrDefaultAsync(p => p.IsActive);
            purposeName = defPurpose?.Name ?? "課後輔導";
        }

        try
        {
            var entry = await _bookingService.JoinWaitlistAsync(slotId, studentId, user.Id, purposeName);
            TempData["SuccessMessage"] = $"已排入候補名單（目前候補順位：第 {entry.Position} 順位）！若有名額釋出，系統將自動遞補為正式預約並發送通知。";
        }
        catch (Exception ex)
        {
            if (ex.Message.Contains("續報") || ex.Message.Contains("退班"))
            {
                TempData["EnrollmentBlockedMessage"] = ex.Message;
            }
            else
            {
                TempData["ErrorMessage"] = ex.Message;
            }
        }

        var dateQuery = SelectedDate?.ToString("yyyy-MM-dd") ?? Request.Query["date"].ToString();
        return RedirectToPage(new { studentId, date = dateQuery });
    }

    public async Task<IActionResult> OnPostConfirmWaitlistAsync(int studentId, int waitlistEntryId)
    {
        var user = await GetCurrentParentOrAdminAsync();
        if (user == null) return RedirectToPage("/Account/Login");

        try
        {
            await _bookingService.ConfirmWaitlistHoldAsync(waitlistEntryId, user.Id);
            TempData["SuccessMessage"] = "候補確認成功！已轉為正式預約並完成扣堂。";
        }
        catch (Exception ex)
        {
            if (ex.Message.Contains("續報") || ex.Message.Contains("退班"))
            {
                TempData["EnrollmentBlockedMessage"] = ex.Message;
            }
            else
            {
                TempData["ErrorMessage"] = ex.Message;
            }
        }

        return RedirectToPage(new { studentId });
    }

    public async Task<IActionResult> OnPostCancelWaitlistAsync(int studentId, int waitlistEntryId)
    {
        var user = await GetCurrentParentOrAdminAsync();
        if (user == null) return RedirectToPage("/Account/Login");

        try
        {
            await _bookingService.CancelWaitlistAsync(waitlistEntryId, user.Id);
            TempData["SuccessMessage"] = "已成功取消該時段的候補登記，後續候補學生順位已自動向前遞補。";
        }
        catch (Exception ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }

        return RedirectToPage(new { studentId });
    }

    public async Task<IActionResult> OnPostCancelBookingAsync(int studentId, int bookingId, string? cancelReason)
    {
        var user = await GetCurrentParentOrAdminAsync();
        if (user == null) return RedirectToPage("/Account/Login");

        try
        {
            var (_, refunded) = await _bookingService.CancelBookingAsync(
                bookingId,
                user.Id,
                cancelReason ?? "家長於網站取消預約");

            TempData["SuccessMessage"] = refunded
                ? "預約已取消（距離開課滿 24 小時，原扣抵堂數已全數退回並產生沖正流水帳）。"
                : "預約已取消（距離開課未滿 24 小時，依規不退還堂數）。";
        }
        catch (Exception ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }

        return RedirectToPage(new { studentId });
    }

    public async Task<IActionResult> OnPostRescheduleAsync(int studentId, int existingBookingId, int targetSlotId)
    {
        var user = await GetCurrentParentOrAdminAsync();
        if (user == null) return RedirectToPage("/Account/Login");

        try
        {
            await _bookingService.RescheduleBookingAsync(existingBookingId, targetSlotId, user.Id);
            TempData["SuccessMessage"] = "同進度改期成功！原預約已退還並轉入新時段。";
        }
        catch (Exception ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }

        return RedirectToPage(new { studentId });
    }

    public async Task<IActionResult> OnPostBindLineAsync(int? studentId, string lineUserId)
    {
        var user = await GetCurrentParentOrAdminAsync();
        if (user == null) return RedirectToPage("/Account/Login");

        user.LineUserId = string.IsNullOrWhiteSpace(lineUserId) ? null : lineUserId.Trim();
        await _db.SaveChangesAsync();
        TempData["SuccessMessage"] = "已更新家長 LINE 通知綁定識別碼（僅用於發送通知）。";
        return RedirectToPage(new { studentId });
    }

    public async Task<IActionResult> OnPostUnbindLineAsync(int? studentId)
    {
        var user = await GetCurrentParentOrAdminAsync();
        if (user == null) return RedirectToPage("/Account/Login");

        user.LineUserId = null;
        await _db.SaveChangesAsync();
        TempData["SuccessMessage"] = "已成功解除 LINE 官方帳號通知綁定。";
        return RedirectToPage(new { studentId });
    }

    private async Task<AppUser?> GetCurrentParentOrAdminAsync()
    {
        var idStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(idStr, out var userId)) return null;
        return await _db.Users.FindAsync(userId);
    }
}
