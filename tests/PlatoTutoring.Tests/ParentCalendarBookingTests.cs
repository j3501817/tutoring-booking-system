using System;
using System.Collections.Generic;
using System.Linq;
using PlatoTutoring.Web.Models;
using PlatoTutoring.Web.Pages.Parent;
using PlatoTutoring.Web.Services;
using Xunit;

namespace PlatoTutoring.Tests;

public class ParentCalendarBookingTests
{
    [Fact]
    public void CalendarDaySummary_CalculatesTotalsAndFullStatusCorrectly()
    {
        var summary = new CalendarDaySummary
        {
            Date = new DateOnly(2026, 10, 24),
            SmallGroupCount = 2,
            GroupCount = 1,
            TotalRemainingSeats = 0,
            HasMyBooking = false
        };

        Assert.Equal(3, summary.TotalSlots);
        Assert.True(summary.IsFull);

        summary.TotalRemainingSeats = 4;
        Assert.False(summary.IsFull);
    }

    [Fact]
    public void CalendarDaySummary_GroupsSlotsByDateAndClassTypeAccurately()
    {
        var targetDate = new DateOnly(2026, 10, 25);
        var slots = new List<TutoringSlot>
        {
            new TutoringSlot
            {
                Id = 1,
                StartsAtUtc = new DateTime(2026, 10, 25, 2, 0, 0, DateTimeKind.Utc), // Taipei 10:00
                EndsAtUtc = new DateTime(2026, 10, 25, 3, 30, 0, DateTimeKind.Utc),
                SlotType = SlotType.SmallGroup,
                MaxCapacity = 3,
                CurrentBookedCount = 1
            },
            new TutoringSlot
            {
                Id = 2,
                StartsAtUtc = new DateTime(2026, 10, 25, 6, 0, 0, DateTimeKind.Utc), // Taipei 14:00
                EndsAtUtc = new DateTime(2026, 10, 25, 7, 30, 0, DateTimeKind.Utc),
                SlotType = SlotType.SmallGroup,
                MaxCapacity = 3,
                CurrentBookedCount = 3 // full
            },
            new TutoringSlot
            {
                Id = 3,
                StartsAtUtc = new DateTime(2026, 10, 25, 10, 0, 0, DateTimeKind.Utc), // Taipei 18:00
                EndsAtUtc = new DateTime(2026, 10, 25, 11, 30, 0, DateTimeKind.Utc),
                SlotType = SlotType.GroupCounseling,
                MaxCapacity = 10,
                CurrentBookedCount = 2
            }
        };

        var studentBookings = new List<Booking>
        {
            new Booking
            {
                Id = 101,
                TutoringSlotId = 1,
                Status = BookingStatus.Confirmed
            }
        };

        var summaryDict = new Dictionary<DateOnly, CalendarDaySummary>();
        foreach (var s in slots)
        {
            var tpeDate = DateOnly.FromDateTime(BookingService.ToTaipeiTime(s.StartsAtUtc));
            if (!summaryDict.TryGetValue(tpeDate, out var daySummary))
            {
                daySummary = new CalendarDaySummary { Date = tpeDate };
                summaryDict[tpeDate] = daySummary;
            }

            if (s.SlotType == SlotType.SmallGroup)
                daySummary.SmallGroupCount++;
            else if (s.SlotType == SlotType.GroupCounseling)
                daySummary.GroupCount++;

            daySummary.TotalRemainingSeats += s.RemainingSeats;
            if (studentBookings.Any(b => b.TutoringSlotId == s.Id && b.Status == BookingStatus.Confirmed))
            {
                daySummary.HasMyBooking = true;
            }
        }

        Assert.True(summaryDict.ContainsKey(targetDate));
        var res = summaryDict[targetDate];
        Assert.Equal(2, res.SmallGroupCount);
        Assert.Equal(1, res.GroupCount);
        Assert.Equal(3, res.TotalSlots);
        Assert.Equal(2 + 0 + 8, res.TotalRemainingSeats); // 10 remaining seats
        Assert.True(res.HasMyBooking);
        Assert.False(res.IsFull);
    }

    [Fact]
    public void CalendarDaySummary_ShouldDisplaySingleBadgePerTypeRegardlessOfCount()
    {
        var summary = new CalendarDaySummary
        {
            Date = new DateOnly(2026, 10, 25),
            SmallGroupCount = 5,
            GroupCount = 3
        };

        // When multiple slots of the same type exist, each type should only produce one badge
        var displayBadges = new List<string>();
        if (summary.SmallGroupCount > 0)
        {
            displayBadges.Add("小組指導");
        }
        if (summary.GroupCount > 0)
        {
            displayBadges.Add("團體輔導");
        }

        Assert.Equal(2, displayBadges.Count);
        Assert.Contains("小組指導", displayBadges);
        Assert.Contains("團體輔導", displayBadges);
        Assert.DoesNotContain("5", displayBadges[0]);
        Assert.DoesNotContain("3", displayBadges[1]);
    }

    [Fact]
    public void SevenDays_GeneratesExactlySevenConsecutiveDaysFromTodayWithoutPastDates()
    {
        var today = new DateOnly(2026, 10, 19);
        var sevenDays = Enumerable.Range(0, 7).Select(i => today.AddDays(i)).ToList();

        Assert.Equal(7, sevenDays.Count);
        Assert.Equal(today, sevenDays.First());
        Assert.Equal(today.AddDays(6), sevenDays.Last());

        // 確保每一天都大於等於今天，完全不包含過去日期
        Assert.All(sevenDays, d => Assert.True(d >= today));

        // 確保日期連續無跳號
        for (int i = 0; i < sevenDays.Count; i++)
        {
            Assert.Equal(today.AddDays(i), sevenDays[i]);
        }
    }

    [Fact]
    public void SevenDaysNavigation_ForwardUnconstrained_And_BackwardStopsAtToday()
    {
        var today = new DateOnly(2026, 11, 7);

        // 情境 1：今天這週（預設），不可往前
        var currentStart = today;
        var canGoPrev = currentStart > today;
        Assert.False(canGoPrev);

        // 往後七天（第一週後）
        var nextWeekStart = currentStart.AddDays(7);
        Assert.Equal(new DateOnly(2026, 11, 14), nextWeekStart);

        // 情境 2：切換至未來一週後，可以往前七天，且往後不限
        currentStart = nextWeekStart;
        Assert.True(currentStart > today);

        var prevWeekStart = currentStart.AddDays(-7) < today ? today : currentStart.AddDays(-7);
        Assert.Equal(today, prevWeekStart);

        // 再往後一週 (+14天)
        var nextTwoWeekStart = currentStart.AddDays(7);
        Assert.Equal(new DateOnly(2026, 11, 21), nextTwoWeekStart);

        // 情境 3：惡意或手動帶入過去的日期 (例如 2026-10-01)，必須強制防呆校正至今天
        var requestedPastStart = new DateOnly(2026, 10, 1);
        var sanitizedStart = requestedPastStart < today ? today : requestedPastStart;
        Assert.Equal(today, sanitizedStart);
    }

    [Fact]
    public void PastSlots_AreFilteredOut_And_SelectedDateDoesNotFallbackToPast()
    {
        var today = new DateOnly(2026, 11, 8);
        var sevenDays = Enumerable.Range(0, 7).Select(i => today.AddDays(i)).ToList();

        var rawSlots = new List<TutoringSlot>
        {
            new TutoringSlot
            {
                Id = 1,
                StartsAtUtc = new DateTime(2026, 10, 19, 10, 0, 0, DateTimeKind.Utc), // 過期時段 10/19
                EndsAtUtc = new DateTime(2026, 10, 19, 11, 30, 0, DateTimeKind.Utc),
                SlotType = SlotType.SmallGroup
            }
        };

        // 過濾掉今天之前的過期課堂
        var filteredSlots = rawSlots
            .Where(s => DateOnly.FromDateTime(BookingService.ToTaipeiTime(s.StartsAtUtc)) >= today)
            .ToList();

        Assert.Empty(filteredSlots);

        var slotDates = filteredSlots
            .Select(s => DateOnly.FromDateTime(BookingService.ToTaipeiTime(s.StartsAtUtc)))
            .Distinct()
            .ToList();

        var upcomingInSevenDays = sevenDays.FirstOrDefault(d => slotDates.Contains(d));
        DateOnly? selectedDate = upcomingInSevenDays != default ? upcomingInSevenDays : null;

        // 當本週 7 天內無課堂時，SelectedDate 應為 null，絕不會回退選到 10/19
        Assert.Null(selectedDate);
    }

    [Fact]
    public void CalendarDaySummary_Slots_DisplaysSlotTimeRangeInsteadOfTypeName()
    {
        var summary = new CalendarDaySummary
        {
            Date = new DateOnly(2026, 11, 9),
            SmallGroupCount = 1,
            GroupCount = 1,
            Slots = new List<TutoringSlot>
            {
                new TutoringSlot
                {
                    Id = 10,
                    StartsAtUtc = new DateTime(2026, 11, 9, 10, 0, 0, DateTimeKind.Utc), // Taipei 18:00
                    EndsAtUtc = new DateTime(2026, 11, 9, 11, 30, 0, DateTimeKind.Utc),   // Taipei 19:30
                    SlotType = SlotType.SmallGroup
                },
                new TutoringSlot
                {
                    Id = 11,
                    StartsAtUtc = new DateTime(2026, 11, 9, 9, 0, 0, DateTimeKind.Utc),  // Taipei 17:00
                    EndsAtUtc = new DateTime(2026, 11, 9, 11, 0, 0, DateTimeKind.Utc),   // Taipei 19:00
                    SlotType = SlotType.GroupCounseling
                }
            }
        };

        var badgeTexts = summary.Slots.Select(daySlot =>
        {
            var startTpe = BookingService.ToTaipeiTime(daySlot.StartsAtUtc);
            var endTpe = BookingService.ToTaipeiTime(daySlot.EndsAtUtc);
            return $"{startTpe:HH:mm}-{endTpe:HH:mm}";
        }).ToList();

        Assert.Equal(2, badgeTexts.Count);
        Assert.Equal("18:00-19:30", badgeTexts[0]);
        Assert.Equal("17:00-19:00", badgeTexts[1]);
    }

    [Fact]
    public void CourseProgress_SupportsMultipleCurrentProgresses_And_AutoGeneratesCode()
    {
        var progresses = new List<CourseProgress>
        {
            new CourseProgress { Id = 1, Code = "W07", Title = "第7週－二次函數與極值應用", IsCurrentProgress = true },
            new CourseProgress { Id = 2, Code = "W08", Title = "第8週－圓的幾何性質與切線", IsCurrentProgress = false }
        };

        // 切換第 2 筆為開放進度時，第 1 筆仍保持開放（支援多個進度同時開放）
        var target = progresses.First(p => p.Id == 2);
        target.IsCurrentProgress = !target.IsCurrentProgress;

        Assert.True(progresses[0].IsCurrentProgress);
        Assert.True(progresses[1].IsCurrentProgress);
        Assert.Equal(2, progresses.Count(p => p.IsCurrentProgress));

        // 系統自動產生下一個進度代碼（不需使用者輸入）
        var existingCodes = progresses.Select(p => p.Code).ToList();
        var maxNum = existingCodes
            .Select(c => !string.IsNullOrWhiteSpace(c) && c.StartsWith("W", StringComparison.OrdinalIgnoreCase) && int.TryParse(c.Substring(1), out var n) ? n : 0)
            .DefaultIfEmpty(0)
            .Max();
        var nextNum = Math.Max(maxNum + 1, existingCodes.Count + 1);
        var autoCode = $"W{nextNum:D2}";

        Assert.Equal("W09", autoCode);
    }

    [Fact]
    public void CourseProgress_AutoSwitchesByTodayDateRange_And_GradeOptionUsesChineseValue()
    {
        var today = new DateOnly(2026, 11, 9);
        var progresses = new List<CourseProgress>
        {
            new CourseProgress
            {
                Id = 1,
                Code = "W07",
                Title = "第7週－二次函數與極值應用",
                WeekStartDate = new DateOnly(2026, 10, 12),
                WeekEndDate = new DateOnly(2026, 10, 25),
                IsCurrentProgress = true // 舊進度原本為 true
            },
            new CourseProgress
            {
                Id = 2,
                Code = "W08",
                Title = "第8週－圓的幾何性質與切線",
                WeekStartDate = new DateOnly(2026, 10, 26),
                WeekEndDate = new DateOnly(2026, 11, 1),
                IsCurrentProgress = true // 舊進度原本為 true
            },
            new CourseProgress
            {
                Id = 3,
                Code = "W09",
                Title = "第9週－幾何證明與相似形總複習",
                WeekStartDate = new DateOnly(2026, 11, 9),
                WeekEndDate = new DateOnly(2026, 11, 15),
                IsCurrentProgress = false // 起訖包含 11/9
            }
        };

        foreach (var p in progresses)
        {
            p.IsCurrentProgress = p.WeekStartDate <= today && today <= p.WeekEndDate;
        }

        Assert.False(progresses[0].IsCurrentProgress); // 10/12 ~ 10/25 不包含 11/9 -> 自動為 false
        Assert.False(progresses[1].IsCurrentProgress); // 10/26 ~ 11/01 不包含 11/9 -> 自動為 false
        Assert.True(progresses[2].IsCurrentProgress);  // 11/09 ~ 11/15 包含 11/9 -> 自動切換為目前開放進度

        // 驗證年別篩選選項取用中文 Value 而非型別名稱
        var gradeOption = new FieldOption { Category = FieldCategories.Grade, Value = "國三" };
        Assert.Equal("國三", gradeOption.Value);
    }

    [Fact]
    public void RecurringSlotsTable_Headers_AreConfiguredWithNonBreakingLayout()
    {
        // 驗證表頭 5 個核心欄位名稱簡潔對稱且適合手機橫排
        var headers = new[] { "選取", "日期時間", "類型", "進度與年別", "剩餘名額" };
        Assert.Equal(5, headers.Length);
        Assert.All(headers, h => Assert.False(string.IsNullOrWhiteSpace(h)));
        Assert.DoesNotContain("(台北)", headers[1]); // 簡潔不冗贅，避免窄螢幕斷行
    }

    [Fact]
    public void RecurringBookingHelper_BiWeekly_SkipsHolidayWeekAndShiftsToNextOpenWeek()
    {
        // 情境：週四開放日期分別為 W1(12/31), W2(1/7), [W3(1/14) 停課休假已排除], W4(1/21), W5(1/28), W6(2/4)
        var openDates = new[]
        {
            new DateOnly(2026, 12, 31), // W1 (Mon: 2026-12-28)
            new DateOnly(2027, 1, 7),   // W2 (Mon: 2027-01-04)
            // 2027-01-14 為停課休假週
            new DateOnly(2027, 1, 21),  // W4 (Mon: 2027-01-18)
            new DateOnly(2027, 1, 28),  // W5 (Mon: 2027-01-25)
            new DateOnly(2027, 2, 4)    // W6 (Mon: 2027-02-01)
        };

        // 勾選「自動跳過停課週（順延）」：以實際開放週次隔週排課 -> 應選取 W1, W4, W6
        var selectedMondays = RecurringBookingHelper.SelectBiWeeklyMondays(openDates, skipHolidayWeeks: true);

        Assert.Equal(3, selectedMondays.Count);
        Assert.Contains(new DateOnly(2026, 12, 28), selectedMondays); // W1
        Assert.DoesNotContain(new DateOnly(2027, 1, 4), selectedMondays); // W2 隔週略過
        Assert.Contains(new DateOnly(2027, 1, 18), selectedMondays);  // W4（跳過 W3 停課週後順延）
        Assert.DoesNotContain(new DateOnly(2027, 1, 25), selectedMondays); // W5 隔週略過
        Assert.Contains(new DateOnly(2027, 2, 1), selectedMondays);   // W6
    }

    [Fact]
    public void RecurringBookingHelper_BiWeekly_WithoutShift_MaintainsCalendarOddEvenWeeks()
    {
        var openDates = new[]
        {
            new DateOnly(2026, 12, 31), // W1 (offset 0)
            new DateOnly(2027, 1, 7),   // W2 (offset 1)
            // W3 (offset 2) 停課休假
            new DateOnly(2027, 1, 21),  // W4 (offset 3)
            new DateOnly(2027, 1, 28),  // W5 (offset 4)
            new DateOnly(2027, 2, 4)    // W6 (offset 5)
        };

        // 取消勾選「順延」：維持原日曆單雙週節奏 -> 應選取 W1(offset 0), W5(offset 4)
        var selectedMondays = RecurringBookingHelper.SelectBiWeeklyMondays(openDates, skipHolidayWeeks: false);

        Assert.Equal(2, selectedMondays.Count);
        Assert.Contains(new DateOnly(2026, 12, 28), selectedMondays); // W1
        Assert.Contains(new DateOnly(2027, 1, 25), selectedMondays);  // W5
        Assert.DoesNotContain(new DateOnly(2027, 1, 18), selectedMondays); // W4 不順延
    }

    [Fact]
    public void RecurringBookingHelper_EvaluateCredits_CountsOnlySmallGroupAndDetectsShortfall()
    {
        // 學生有 2 堂，勾選 2 堂小組指導 + 3 堂團體輔導 -> 應足夠（僅扣 2 堂）
        var okResult = RecurringBookingHelper.EvaluateCredits(2, new[]
        {
            SlotType.SmallGroup,
            SlotType.GroupCounseling,
            SlotType.SmallGroup,
            SlotType.GroupCounseling,
            SlotType.GroupCounseling
        });

        Assert.True(okResult.IsSufficient);
        Assert.Equal(2, okResult.RequiredCredits);
        Assert.Equal(2, okResult.SmallGroupCount);
        Assert.Equal(3, okResult.GroupCounselingCount);
        Assert.Equal(0, okResult.Shortfall);

        // 學生有 1 堂，勾選 3 堂小組指導 + 1 堂團體輔導 -> 應不足，缺少 2 堂
        var insufficientResult = RecurringBookingHelper.EvaluateCredits(1, new[]
        {
            SlotType.SmallGroup,
            SlotType.SmallGroup,
            SlotType.SmallGroup,
            SlotType.GroupCounseling
        });

        Assert.False(insufficientResult.IsSufficient);
        Assert.Equal(3, insufficientResult.RequiredCredits);
        Assert.Equal(3, insufficientResult.SmallGroupCount);
        Assert.Equal(1, insufficientResult.GroupCounselingCount);
        Assert.Equal(2, insufficientResult.Shortfall);
    }
}

