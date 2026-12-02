<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Margin="36,12,36,20">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
    <Grid Grid.Row="0" Margin="0,0,0,10"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
      <StackPanel Orientation="Horizontal" VerticalAlignment="Center"><TextBlock Text="Раздел" Style="{StaticResource Muted}" VerticalAlignment="Center" Margin="0,0,10,0"/><ComboBox ItemsSource="{Binding Structure.Sections}" DisplayMemberPath="Title" SelectedIndex="{Binding Structure.SectionIndex, Mode=TwoWay}" Width="230"/><TextBlock Text="{Binding Structure.Status}" Style="{StaticResource Muted}" VerticalAlignment="Center" Margin="16,0,0,0"/></StackPanel>
      <Button Grid.Column="1" Content="Отменить изменения" Command="{Binding Structure.RevertCmd}" Margin="0,0,8,0" Padding="14,6"/>
      <Button Grid.Column="2" Content="Применить" Command="{Binding Structure.ApplyCmd}" Style="{StaticResource PrimaryButton}" Padding="18,6"/>
    </Grid>
    <TextBlock Grid.Row="1" Text="{Binding Structure.Notice}" Visibility="{Vis Structure.HasNotice}" Foreground="#E5484D" TextWrapping="Wrap" Margin="0,0,0,8"/>
    <Grid Grid.Row="2" Visibility="{Vis Structure.IsList}">
      <Grid.ColumnDefinitions><ColumnDefinition Width="380"/><ColumnDefinition Width="16"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
      <Border Style="{StaticResource Card}" Padding="0"><Grid>
        <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
        <Button x:Name="AddBtn" Margin="12,12,12,8" Padding="14,6" HorizontalAlignment="Stretch"><StackPanel Orientation="Horizontal" HorizontalAlignment="Center"><Icon Glyph="E710" Size="13" Margin="0,0,8,0"/><TextBlock Text="{Binding Structure.AddText}"/></StackPanel></Button>
        <ListView Grid.Row="1" x:Name="ItemList" ItemsSource="{Binding Structure.Items}" SelectedItem="{Binding Structure.Selected, Mode=TwoWay}" SelectionMode="Single">
          <ListView.ItemTemplate><DataTemplate><StackPanel Padding="4,8"><TextBlock Text="{Binding Title}" TextTrimming="CharacterEllipsis"/><TextBlock Text="{Binding Sub}" Style="{StaticResource Muted}" TextTrimming="CharacterEllipsis"/></StackPanel></DataTemplate></ListView.ItemTemplate>
        </ListView>
        <TextBlock Grid.Row="1" Text="{Binding Structure.EmptyText}" Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="18,14" VerticalAlignment="Top" IsHitTestVisible="False" x:Name="EmptyText"/>
        <StackPanel Grid.Row="2" Orientation="Horizontal" Margin="12,8,12,12" Spacing="8"><Button Content="Вверх" Command="{Binding Structure.UpCmd}" Padding="12,5"/><Button Content="Вниз" Command="{Binding Structure.DownCmd}" Padding="12,5"/><Button Content="Удалить" Command="{Binding Structure.RemoveCmd}" Padding="12,5"/></StackPanel>
      </Grid></Border>
      <Border Grid.Column="2" Style="{StaticResource Card}" Padding="18,14"><Grid>
        <TextBlock Text="Выберите элемент слева" Style="{StaticResource Muted}" Visibility="{Vis Structure.NoSelection}"/>
        <ContentControl x:Name="FormHost" Visibility="{Vis Structure.HasSelected}"/>
      </Grid></Border>
    </Grid>
    <ScrollViewer Grid.Row="2" VerticalScrollBarVisibility="Auto" Visibility="{Vis Structure.IsGeneral}"><ItemsControl x:Name="GeneralHost"/></ScrollViewer>
    <Border Grid.Row="3" Style="{StaticResource Card}" Padding="18,14" Margin="0,12,0,0" Visibility="{Vis Structure.HasFinal}"><ContentControl x:Name="FinalHost" HorizontalContentAlignment="Stretch"/></Border>
  </Grid>
</UserControl>
